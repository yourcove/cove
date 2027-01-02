using System.Buffers;
using System.Numerics;
using System.Runtime.InteropServices;
using Npgsql;

namespace Cove.Data.Services;

// One bounded matrix per database. Only the owner may mutate or search it, under its gate.
// Store the original float32 coordinates, not query results or a compressed approximation.
internal interface IVideoVectorStore : IDisposable
{
    int Count { get; }
    int DiskBlocks { get; }
    void SetBudget(int maxMiB, CancellationToken ct);
    void Forget(int host);
    Task LoadAsync(NpgsqlConnection conn, NpgsqlTransaction tx, int[]? hosts, CancellationToken ct);
    int[] Nearest(Pgvector.Vector query, int k, int[]? allowed, CancellationToken ct);
}

internal sealed class VideoVectorMatrix(int maxMiB) : IVideoVectorStore
{
    private const int Dim = 1024;
    private const int RowsPerBlock = 1024;
    private const int BlockFloats = RowsPerBlock * Dim;
    // A 1024-term float32 reduction has a rounding bound near 0.000061 per
    // normalized dot product. Allow for both norms, both implementations and both
    // sides of the kth-place boundary, then have pgvector order the entire band.
    private const float RoundingGuard = 0.001f;
    private const long BlockBytes = BlockFloats * sizeof(float);
    private static long BlockLimit(int mb) => (long)mb * 1024 * 1024 / (BlockBytes + 65536);
    private long _maxBlocks = BlockLimit(maxMiB);
    private sealed class Block(float[]? values)
    {
        public float[]? Values = values;
        public int DiskSlot = -1;
        public readonly int[] Ids = new int[RowsPerBlock];
        public readonly int[] Hosts = new int[RowsPerBlock];
        public readonly float[] InverseNorm = new float[RowsPerBlock];
        public readonly float[] Scores = new float[RowsPerBlock];
    }
    private readonly List<Block> _blocks = [];
    private readonly Dictionary<int, List<int>> _byHost = [];
    private readonly Stack<int> _free = [];
    private readonly Stack<int> _freeDiskSlots = [];
    private FileStream? _spill;
    private int _nextSlot;
    private int _extent;
    public int Count => _extent - _free.Count;
    public int DiskBlocks => _nextSlot - _freeDiskSlots.Count;
    internal string? OverflowPath => _spill?.Name;

    private void AssignDiskSlot(Block block)
    {
        if (_spill == null)
        {
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew, Access = FileAccess.ReadWrite, Share = FileShare.None,
                Options = FileOptions.DeleteOnClose | FileOptions.RandomAccess, BufferSize = 1
            };
            if (!OperatingSystem.IsWindows())
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            _spill = new FileStream(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()), options);
        }
        block.DiskSlot = _freeDiskSlots.TryPop(out var slot) ? slot : _nextSlot++;
    }

    private void ReadBlock(int index, Span<float> destination)
    {
        var rows = Math.Min(RowsPerBlock, _extent - index * RowsPerBlock);
        var remaining = MemoryMarshal.AsBytes(destination[..(rows * Dim)]);
        long offset = _blocks[index].DiskSlot * BlockBytes;
        while (!remaining.IsEmpty)
        {
            var n = RandomAccess.Read(_spill!.SafeFileHandle, remaining, offset);
            if (n == 0) throw new EndOfStreamException("Incomplete video vector block");
            remaining = remaining[n..];
            offset += n;
        }
    }

    // The owner serializes transfers and queries. Each completed block is valid on
    // its own, so a canceled transfer can resume on the next pass.
    public void SetBudget(int maxMiB, CancellationToken ct)
    {
        var limit = BlockLimit(maxMiB);
        if (limit == _maxBlocks) return;
        _maxBlocks = -1; // Retry any interrupted transfer even if the preference changes back.
        for (var i = 0; i < _blocks.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var block = _blocks[i];
            if (i < limit && block.Values == null)
            {
                var buffer = GC.AllocateUninitializedArray<float>(BlockFloats);
                ReadBlock(i, buffer);
                block.Values = buffer;
                _freeDiskSlots.Push(block.DiskSlot);
                block.DiskSlot = -1;
            }
            else if (i >= limit && block.Values != null)
            {
                AssignDiskSlot(block);
                var rows = Math.Min(RowsPerBlock, _extent - i * RowsPerBlock);
                RandomAccess.Write(_spill!.SafeFileHandle, MemoryMarshal.AsBytes(block.Values.AsSpan(0, rows * Dim)),
                    block.DiskSlot * BlockBytes);
                block.Values = null;
            }
        }
        _maxBlocks = limit;
        if (DiskBlocks == 0) CloseSpill();
    }

    private void CloseSpill()
    {
        _spill?.Dispose();
        _spill = null;
        _nextSlot = 0;
        _freeDiskSlots.Clear();
    }

    public void Dispose() => CloseSpill();

    public void Forget(int host)
    {
        if (!_byHost.Remove(host, out var rows)) return;
        foreach (var index in rows)
        {
            _blocks[index / RowsPerBlock].Ids[index % RowsPerBlock] = 0;
            _free.Push(index);
        }
    }

    public async Task LoadAsync(NpgsqlConnection conn, NpgsqlTransaction tx, int[]? hosts, CancellationToken ct)
    {
        const string from = """
            FROM public.embeddings
            WHERE "Modality" = 1 AND "HostType" = 1 AND "KindFamily" = 'semantic.v1'
              AND "Kind" = 'visual.semantic.v1' AND "Dim" = 1024 AND "IsSemantic"
              AND "SourceKey" = 'ext:ai.visual'
            """;
        const string sql = "SELECT \"Id\", \"HostId\", \"Vector\" " + from;
        await using var cmd = new NpgsqlCommand(hosts == null ? sql : sql + " AND \"HostId\" = ANY($1)", conn, tx)
            { CommandTimeout = 300 };
        if (hosts != null) cmd.Parameters.Add(new NpgsqlParameter<int[]> { TypedValue = hosts });
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            Add(reader.GetInt32(0), reader.GetInt32(1), reader.GetFieldValue<Pgvector.Vector>(2).Memory.Span);
    }

    private void Add(int id, int host, ReadOnlySpan<float> value)
    {
        if (id <= 0 || host <= 0 || value.Length != Dim)
            throw new InvalidDataException("Unexpected video embedding. Use PostgreSQL exact search.");
        var norm = Dot(value, value);
        // Keep the SIMD kernel away from underflow, overflow and degenerate vectors.
        if (!(norm is >= 1e-10f and <= 1e10f))
            throw new InvalidDataException("Unusual vector magnitude. Use PostgreSQL exact search.");
        var index = _free.TryPop(out var recycled) ? recycled : _extent++;
        if (index / RowsPerBlock == _blocks.Count)
        {
            var next = new Block(_blocks.Count < _maxBlocks ? GC.AllocateUninitializedArray<float>(BlockFloats) : null);
            if (next.Values == null) AssignDiskSlot(next);
            _blocks.Add(next);
        }
        var block = _blocks[index / RowsPerBlock];
        var row = index % RowsPerBlock;
        block.Ids[row] = id;
        block.Hosts[row] = host;
        block.InverseNorm[row] = 1f / MathF.Sqrt(norm);
        if (block.Values is { } values)
            value.CopyTo(values.AsSpan(row * Dim, Dim));
        else
            RandomAccess.Write(_spill!.SafeFileHandle, MemoryMarshal.AsBytes(value),
                block.DiskSlot * BlockBytes + row * Dim * sizeof(float));
        if (!_byHost.TryGetValue(host, out var rows)) _byHost.Add(host, rows = []);
        rows.Add(index);
    }

    private static float Dot(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        var x = MemoryMarshal.Cast<float, Vector<float>>(a);
        var y = MemoryMarshal.Cast<float, Vector<float>>(b);
        Vector<float> s0 = default, s1 = default, s2 = default, s3 = default;
        for (var i = 0; i < x.Length; i += 4)
        {
            s0 += x[i] * y[i];
            s1 += x[i + 1] * y[i + 1];
            s2 += x[i + 2] * y[i + 2];
            s3 += x[i + 3] * y[i + 3];
        }
        return System.Numerics.Vector.Sum((s0 + s1) + (s2 + s3));
    }

    public int[] Nearest(Pgvector.Vector query, int k, int[]? allowed, CancellationToken ct)
    {
        var q = query.ToArray();
        if (q.Length != Dim || k <= 0) throw new ArgumentOutOfRangeException();
        var norm = Dot(q, q);
        if (!(norm is >= 1e-10f and <= 1e10f))
            throw new InvalidDataException("Unexpected query vector.");
        var inverse = 1f / MathF.Sqrt(norm);
        var filter = allowed?.ToHashSet();
        var options = new ParallelOptions
        {
            CancellationToken = ct,
            MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 8)
        };
        Parallel.For(0, _blocks.Count, options, i =>
        {
            var block = _blocks[i];
            if (block.Values != null)
                Score(block, block.Values);
            else
            {
                var rented = ArrayPool<float>.Shared.Rent(BlockFloats);
                try
                {
                    ReadBlock(i, rented);
                    Score(block, rented);
                }
                finally { ArrayPool<float>.Shared.Return(rented); }
            }
        });
        void Score(Block block, float[] values)
        {
            for (int row = 0; row < RowsPerBlock; row++)
            {
                if (block.Ids[row] == 0 || (filter != null && !filter.Contains(block.Hosts[row])))
                {
                    block.Scores[row] = float.NegativeInfinity;
                    continue;
                }
                block.Scores[row] = Dot(values.AsSpan(row * Dim, Dim), q) * block.InverseNorm[row] * inverse;
            }
        }
        // Keep ties and near-ties as well. PostgreSQL applies its own cosine arithmetic to
        // the finalists so rounding in the SIMD reduction cannot decide borderline matches.
        var heap = new PriorityQueue<int, float>();
        var floor = float.NegativeInfinity;
        foreach (var block in _blocks)
        {
            ct.ThrowIfCancellationRequested();
            foreach (var score in block.Scores)
            {
                if (score <= floor) continue;
                if (heap.Count < k) heap.Enqueue(0, score);
                else heap.DequeueEnqueue(0, score);
                if (heap.Count == k) heap.TryPeek(out _, out floor);
            }
        }
        var result = new List<int>();
        foreach (var block in _blocks)
            for (var row = 0; row < RowsPerBlock; row++)
                if (block.Scores[row] > float.NegativeInfinity && block.Scores[row] >= floor - RoundingGuard)
                    result.Add(block.Ids[row]);
        return result.ToArray();
    }
}
