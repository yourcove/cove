using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Cove.Api.Services.Health.Checks;
using Cove.Core.Common;
using Cove.Core.Entities;
using Cove.Core.Interfaces;
using Cove.Data;
using Microsoft.EntityFrameworkCore;

namespace Cove.Api.Services.Health;

public sealed record FileHealthDiagnosticsResponse(FileHealthDiagnosticsReport Report, string Markdown);

/// <summary>
/// What Cove can tell about one problem file without the user running any tool: the validator's verdict now, the
/// container's top-level layout and ffprobe's own reading. Names and folders are left out unless
/// <see cref="IncludesNames"/> is set, and only technical metadata tags are ever kept, so the report can be pasted into a
/// public issue as it is.
/// </summary>
public sealed record FileHealthDiagnosticsReport(
    DateTime GeneratedAt,
    string CoveVersion,
    string OperatingSystem,
    string? FfprobeVersion,
    bool IncludesNames,
    FileHealthDiagnosticsIssue Issue,
    FileHealthDiagnosticsFile File,
    FileHealthDiagnosticsVerdict? Verdict,
    FileHealthContainerLayout? Container,
    FileHealthFfprobeReading? Ffprobe);

public sealed record FileHealthDiagnosticsIssue(string CheckId, string Code, string EntityKind, bool Imported, string? Detail);

/// <param name="ReadError">Why the file could be found but not opened or read, such as a permission or disk error.</param>
public sealed record FileHealthDiagnosticsFile(string Name, string? Path, string Extension, string MediaKind, bool Exists, long? SizeBytes, DateTime? ModifiedAt, string? ReadError = null);

/// <param name="Status">ready, deferred, invalid or failed, as a scan would judge the file now.</param>
/// <param name="RejectedBy">For an invalid file, which part of validation rejected it: container structure, ffprobe, or the format reader.</param>
public sealed record FileHealthDiagnosticsVerdict(string Status, string? Reason, string? RejectedBy, string? ContainerCheck);

public sealed record FileHealthContainerBox(int Index, string Type, long Offset, long DeclaredSize, int HeaderSize, long End, long MissingBytes, string? Note);

/// <param name="TotalBoxes">Top-level boxes walked; only the first <see cref="FileHealthDiagnostics.MaxListedBoxes"/> are listed.</param>
public sealed record FileHealthContainerLayout(
    string Format,
    long FileSize,
    string? MajorBrand,
    IReadOnlyList<FileHealthContainerBox> Boxes,
    int TotalBoxes,
    bool HasMovie,
    bool HasMediaData,
    bool IsFragmented,
    long TrailingBytes,
    string Summary);

public sealed record FileHealthFfprobeStream(int Index, string? Type, string? Codec, string? Profile, int? Width, int? Height, string? PixelFormat, int? SampleRate, int? Channels, string? FrameRate, double? DurationSeconds, IReadOnlyDictionary<string, string> Tags);

public sealed record FileHealthFfprobeReading(
    string Status,
    int? ExitCode,
    string? FormatName,
    string? FormatLongName,
    double? DurationSeconds,
    long? BitRate,
    int? StreamCount,
    IReadOnlyList<FileHealthFfprobeStream> Streams,
    IReadOnlyDictionary<string, string> FormatTags,
    IReadOnlyList<string> Errors);

/// <summary>
/// Builds <see cref="FileHealthDiagnosticsReport"/>s. Reads only box headers and runs bounded ffprobe processes; a file
/// that cannot be opened still gets a report that says so.
/// </summary>
public sealed class FileHealthDiagnostics(CoveContext db, IScanFileValidator validator, CoveConfiguration config)
{
    internal const int MaxListedBoxes = 200;
    private const int MaxWalkedBoxes = 4_096;
    private const int MaxErrorLines = 40;
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(30);
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    // Each report starts ffprobe processes; a few at a time is plenty for a dialog a person opens.
    private static readonly SemaphoreSlim Concurrency = new(2, 2);
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string?> VersionByPath = new(StringComparer.Ordinal);

    // Technical tags that say how a file was written, never what it shows. Titles, comments, artists, locations,
    // creation times and device details can identify people or places, so they are never included.
    private static readonly HashSet<string> TechnicalTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "major_brand", "minor_version", "compatible_brands", "encoder", "handler_name", "vendor_id", "language",
    };

    /// <summary>Runs ffprobe with the given arguments; replaceable in tests, which may have no ffprobe.</summary>
    internal Func<IReadOnlyList<string>, CancellationToken, Task<FfmpegProcessResult>>? RunFfprobe { get; set; }

    public async Task<FileHealthDiagnosticsResponse?> BuildAsync(long issueId, bool includeNames, CancellationToken ct)
    {
        var issue = await db.FileHealthIssues.AsNoTracking().FirstOrDefaultAsync(item => item.Id == issueId, ct);
        if (issue is null) return null;

        var path = issue.FileId > 0 ? await LibraryFileInspector.PhysicalPathAsync(db, issue.FileId, ct) ?? issue.Path : issue.Path;
        var nativePath = string.IsNullOrWhiteSpace(path) ? null : FilesystemPaths.ToNativePath(path);
        var info = nativePath is null ? null : new FileInfo(nativePath);
        var exists = info?.Exists == true;
        var kind = MediaKindOf(issue);
        var extension = info?.Extension.ToLowerInvariant() ?? string.Empty;
        // Detail and older text were recorded against the issue's own path, which can differ from where the bytes are now.
        var redactor = new Redactor([path, issue.Path], includeNames, extension);

        FileHealthDiagnosticsVerdict? verdict = null;
        FileHealthContainerLayout? layout = null;
        FileHealthFfprobeReading? ffprobe = null;
        string? ffprobeVersion = null;
        string? readError = null;
        if (exists)
        {
            await Concurrency.WaitAsync(ct);
            try
            {
                string? containerCheck = null;
                try
                {
                    if (kind is ScanMediaKind.Video or ScanMediaKind.Audio)
                        containerCheck = await ScanFileValidator.ValidateDeclaredContainerLengthAsync(nativePath!, ct);
                    layout = await ReadIsoBmffLayoutAsync(nativePath!, ct);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    readError = redactor.Text(ex.Message);
                }
                var validation = await validator.ValidateAsync(nativePath!, info!.Length, ScanPath.NormalizeFileModTime(info.LastWriteTimeUtc), kind, ct);
                verdict = new FileHealthDiagnosticsVerdict(
                    validation.Status.ToString().ToLowerInvariant(),
                    redactor.Text(validation.Reason),
                    validation.Status != ScanFileValidationStatus.Invalid ? null
                        : containerCheck is not null ? "container structure"
                        : kind is ScanMediaKind.Video or ScanMediaKind.Audio ? "ffprobe"
                        : "format reader",
                    containerCheck);
                // Archives and text are not media ffprobe reads; its "rejected" would only be noise.
                if (kind is not (ScanMediaKind.Gallery or ScanMediaKind.Text))
                    (ffprobe, ffprobeVersion) = await ReadFfprobeAsync(nativePath!, redactor, ct);
            }
            finally
            {
                Concurrency.Release();
            }
        }

        var report = new FileHealthDiagnosticsReport(
            DateTime.UtcNow,
            Cove.Core.Common.CoveVersion.Display,
            RuntimeInformation.OSDescription,
            ffprobeVersion,
            includeNames,
            new FileHealthDiagnosticsIssue(issue.CheckId, issue.Code, issue.EntityKind, issue.EntityKind != HealthEntityKinds.Unimported, redactor.Text(issue.Detail)),
            new FileHealthDiagnosticsFile(redactor.FileName, includeNames ? path : null, extension, kind.ToString().ToLowerInvariant(), exists,
                exists ? info!.Length : null, exists ? info!.LastWriteTimeUtc : null, readError),
            verdict,
            layout,
            ffprobe);
        return new FileHealthDiagnosticsResponse(report, ToMarkdown(report));
    }

    private static ScanMediaKind MediaKindOf(FileHealthIssue issue) => issue.EntityKind switch
    {
        HealthEntityKinds.Video => ScanMediaKind.Video,
        HealthEntityKinds.Audio => ScanMediaKind.Audio,
        HealthEntityKinds.Image => ScanMediaKind.Image,
        HealthEntityKinds.Gallery => ScanMediaKind.Gallery,
        HealthEntityKinds.Text => ScanMediaKind.Text,
        _ => UnreadableMediaHealthCheck.ReadMediaKind(issue.DataJson) ?? ScanMediaKind.Video,
    };

    private static string N(long value) => value.ToString("N0", Inv);

    /// <summary>
    /// Walks the top-level boxes of an MP4/QuickTime file the way the scan's structure check does, recording each one
    /// instead of stopping at the first problem, so a reader can tell a cut-off copy from bytes appended after a
    /// complete movie. Returns null for any other container.
    /// </summary>
    internal static async Task<FileHealthContainerLayout?> ReadIsoBmffLayoutAsync(string path, CancellationToken ct)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, useAsync: true);
        var length = stream.Length;
        var header = new byte[16];
        if (length < 8) return null;
        await stream.ReadExactlyAsync(header.AsMemory(0, 8), ct);
        if (!ScanFileValidator.IsoBmffLeadingBoxTypes.Contains(Encoding.ASCII.GetString(header, 4, 4), StringComparer.Ordinal))
            return null;

        var boxes = new List<FileHealthContainerBox>();
        string? majorBrand = null;
        long offset = 0;
        var total = 0;
        bool hasMovie = false, hasMediaData = false, isFragmented = false;
        long trailing = 0;
        var summary = "Every top-level box fits inside the file.";
        while (offset < length && total < MaxWalkedBoxes)
        {
            ct.ThrowIfCancellationRequested();
            var remaining = length - offset;
            var complete = hasMovie && hasMediaData && !isFragmented;
            if (remaining < 8)
            {
                trailing = remaining;
                stream.Position = offset;
                await stream.ReadExactlyAsync(header.AsMemory(0, (int)remaining), ct);
                // The same tails the scan's check accepts are described as harmless rather than as damage.
                summary = header.AsSpan(0, (int)remaining).IndexOfAnyExcept((byte)0) < 0
                    ? $"The file ends with {remaining} zero byte(s) of padding after the last box, which Cove accepts."
                    : complete
                        ? $"The movie is complete; the file ends with {remaining} extra byte(s) after it, which Cove accepts."
                        : $"The file ends {remaining} byte(s) into what would be another box header.";
                break;
            }
            stream.Position = offset;
            await stream.ReadExactlyAsync(header.AsMemory(0, 8), ct);
            var size32 = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(0, 4));
            var type = BoxType(header.AsSpan(4, 4));
            if (complete && !IsPrintable(type))
            {
                trailing = remaining;
                summary = $"The movie is complete; the last {N(remaining)} bytes after it are not a box, which Cove accepts.";
                break;
            }
            var headerSize = 8;
            long size = size32;
            string? note = null;
            if (size32 == 1)
            {
                if (remaining < 16)
                {
                    Add(type, size32, 8, "the 64-bit size field is cut off");
                    summary = "The file ends inside an extended box header.";
                    break;
                }
                await stream.ReadExactlyAsync(header.AsMemory(8, 8), ct);
                var size64 = BinaryPrimitives.ReadUInt64BigEndian(header.AsSpan(8, 8));
                headerSize = 16;
                if (size64 > long.MaxValue)
                {
                    Add(type, long.MaxValue, headerSize, "declares a 64-bit size larger than any file");
                    summary = $"Box {total - 1} ({type}) declares a size Cove does not support.";
                    break;
                }
                size = (long)size64;
            }
            else if (size32 == 0)
            {
                size = remaining;
                note = "size 0: extends to the end of the file";
            }

            if (type == "ftyp" && majorBrand is null && size >= headerSize + 4 && remaining >= headerSize + 4)
            {
                var brand = new byte[4];
                stream.Position = offset + headerSize;
                await stream.ReadExactlyAsync(brand, ct);
                majorBrand = BoxType(brand);
            }
            hasMovie |= type == "moov";
            hasMediaData |= type == "mdat";
            isFragmented |= type == "moof";

            if (size < headerSize)
            {
                summary = $"Box {total} ({type}) declares an impossible size of {N(size)} bytes; whatever follows cannot be read as boxes.";
                Add(type, size, headerSize, "declared size is smaller than its own header");
                break;
            }
            if (size > remaining)
            {
                Add(type, size, headerSize, "runs past the end of the file");
                summary = $"Box {total - 1} ({type}) declares {N(size)} bytes but only {N(remaining)} remain: {N(size - remaining)} bytes are missing.";
                if (!hasMovie && type == "mdat")
                    summary += " No movie header (moov) comes before it, and writers usually add that last, so the file looks cut off by an interrupted copy, download or recording.";
                break;
            }
            Add(type, size, headerSize, note);
            offset += size;
        }
        if (total >= MaxWalkedBoxes && offset < length)
            summary = $"Stopped after {N(MaxWalkedBoxes)} top-level boxes.";

        return new FileHealthContainerLayout("ISO base media (MP4/QuickTime)", length, majorBrand, boxes, total, hasMovie, hasMediaData, isFragmented, trailing, summary);

        void Add(string type, long size, int headerSize, string? note)
        {
            var end = size > long.MaxValue - offset ? long.MaxValue : offset + size;
            if (boxes.Count < MaxListedBoxes)
                boxes.Add(new FileHealthContainerBox(total, type, offset, size, headerSize, end, Math.Max(0, end - length), note));
            total++;
        }
    }

    // Box types are four bytes. Shown as text only when they are letters, digits, spaces or a few safe symbols, so a
    // stray byte can never break the report's table or code spans.
    private static string BoxType(ReadOnlySpan<byte> bytes)
    {
        foreach (var value in bytes)
            if (!(char.IsAsciiLetterOrDigit((char)value) || value is (byte)' ' or (byte)'-' or (byte)'_' or (byte)'.' or (byte)'@' or 0xA9))
                return "0x" + Convert.ToHexString(bytes);
        return Encoding.Latin1.GetString(bytes);
    }

    private static bool IsPrintable(string type) => !type.StartsWith("0x", StringComparison.Ordinal);

    private async Task<(FileHealthFfprobeReading? Reading, string? Version)> ReadFfprobeAsync(string path, Redactor redactor, CancellationToken ct)
    {
        var (run, ffprobePath) = RunFfprobe is { } injected ? (injected, (string?)null) : DefaultRunner();
        if (run is null)
            return (Unavailable("FFprobe is not available to Cove."), null);

        try
        {
            string? version;
            if (ffprobePath is not null && VersionByPath.TryGetValue(ffprobePath, out var cached))
                version = cached;
            else
            {
                var versionOutput = await run(["-version"], ct);
                version = versionOutput.StandardOutput.Split('\n', 2)[0].Trim() is { Length: > 0 } line ? line : null;
                if (ffprobePath is not null) VersionByPath[ffprobePath] = version;
            }
            // "-i" keeps any path, even one an odd name makes look like an option, an input.
            var result = await run(["-v", "error", "-print_format", "json", "-show_error", "-show_format", "-show_streams", "-ignore_chapters", "1", "-i", path], ct);
            return (Parse(result, redactor), version);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or FileNotFoundException or DirectoryNotFoundException)
        {
            return (Unavailable("FFprobe could not be started."), null);
        }
    }

    private static FileHealthFfprobeReading Unavailable(string message)
        => new("unavailable", null, null, null, null, null, null, [], new Dictionary<string, string>(), [message]);

    private static FileHealthFfprobeReading Parse(FfmpegProcessResult result, Redactor redactor)
    {
        var errors = result.StandardError.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Take(MaxErrorLines).Select(line => redactor.Text(line)!).ToList();
        if (result.TimedOut)
            return new FileHealthFfprobeReading("timed out", null, null, null, null, null, null, [], new Dictionary<string, string>(), errors);

        string? formatName = null, formatLongName = null;
        double? duration = null;
        long? bitRate = null;
        int? streamCount = null;
        var streams = new List<FileHealthFfprobeStream>();
        IReadOnlyDictionary<string, string> formatTags = new Dictionary<string, string>();
        try
        {
            if (!string.IsNullOrWhiteSpace(result.StandardOutput))
            {
                using var document = JsonDocument.Parse(result.StandardOutput);
                var root = document.RootElement;
                if (root.TryGetProperty("error", out var error) && error.TryGetProperty("string", out var message)
                    && redactor.Text(message.GetString()) is { } redacted && !errors.Any(line => line.Contains(redacted, StringComparison.Ordinal)))
                    errors.Add(redacted);
                if (root.TryGetProperty("format", out var format))
                {
                    formatName = String(format, "format_name");
                    formatLongName = String(format, "format_long_name");
                    duration = Double(format, "duration");
                    bitRate = long.TryParse(String(format, "bit_rate"), NumberStyles.Integer, Inv, out var rate) ? rate : null;
                    streamCount = format.TryGetProperty("nb_streams", out var count) && count.TryGetInt32(out var parsed) ? parsed : null;
                    formatTags = Tags(format, redactor);
                }
                if (root.TryGetProperty("streams", out var list) && list.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in list.EnumerateArray())
                    {
                        streams.Add(new FileHealthFfprobeStream(
                            item.TryGetProperty("index", out var index) && index.TryGetInt32(out var i) ? i : streams.Count,
                            String(item, "codec_type"), String(item, "codec_name"), String(item, "profile"),
                            Int(item, "width"), Int(item, "height"), String(item, "pix_fmt"),
                            int.TryParse(String(item, "sample_rate"), NumberStyles.Integer, Inv, out var sampleRate) ? sampleRate : null,
                            Int(item, "channels"), String(item, "avg_frame_rate") is { } fps && fps != "0/0" ? fps : null,
                            Double(item, "duration"), Tags(item, redactor)));
                    }
                }
            }
        }
        catch (JsonException)
        {
            errors.Add("FFprobe printed output Cove could not parse.");
        }

        var status = result.ExitCode != 0 ? "rejected" : errors.Count > 0 ? "read with errors" : "read cleanly";
        return new FileHealthFfprobeReading(status, result.ExitCode, formatName, formatLongName, duration, bitRate, streamCount, streams, formatTags, errors);
    }

    private (Func<IReadOnlyList<string>, CancellationToken, Task<FfmpegProcessResult>>? Run, string? Path) DefaultRunner()
    {
        var ffprobe = FfmpegExecutableLocator.FindFfprobe(config);
        return ffprobe is null ? (null, null) : ((arguments, ct) => FfmpegProcessRunner.RunAsync(ffprobe, arguments, ProbeTimeout, ct), ffprobe);
    }

    private static string? String(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static int? Int(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var parsed) ? parsed : null;

    private static double? Double(JsonElement element, string name)
        => double.TryParse(String(element, name), NumberStyles.Float, Inv, out var parsed) ? parsed : null;

    private static IReadOnlyDictionary<string, string> Tags(JsonElement element, Redactor redactor)
    {
        var tags = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!element.TryGetProperty("tags", out var values) || values.ValueKind != JsonValueKind.Object) return tags;
        foreach (var tag in values.EnumerateObject())
            if (TechnicalTags.Contains(tag.Name) && tag.Value.ValueKind == JsonValueKind.String)
                tags[tag.Name] = redactor.Text(tag.Value.GetString())!;
        return tags;
    }

    /// <summary>Replaces every known path of the file, its folders and its names in free text unless names are included.</summary>
    private sealed class Redactor
    {
        private readonly List<(string Find, string Replace)> replacements = [];

        public Redactor(IEnumerable<string?> paths, bool includeNames, string extension)
        {
            IncludeNames = includeNames;
            var known = paths.Where(path => !string.IsNullOrWhiteSpace(path)).Select(path => path!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            FileName = includeNames && known.Count > 0 ? Path.GetFileName(FilesystemPaths.ToNativePath(known[0])) : "file" + extension;
            if (includeNames) return;
            foreach (var path in known)
            {
                foreach (var form in new[] { path, FilesystemPaths.ToNativePath(path), path.Replace('\\', '/') }.Distinct())
                {
                    replacements.Add((form, FileName));
                    var folder = Path.GetDirectoryName(form);
                    // A bare filesystem root ("/", "C:\") is not a name, and replacing it would mangle every separator.
                    if (folder is { Length: > 3 }) replacements.Add((folder, "[folder]"));
                    var name = Path.GetFileName(form);
                    if (name.Length > 0) replacements.Add((name, FileName));
                }
            }
            // Longest first, so a whole path is replaced before the folder or name inside it.
            replacements.Sort((a, b) => b.Find.Length.CompareTo(a.Find.Length));
        }

        public bool IncludeNames { get; }
        public string FileName { get; }

        public string? Text(string? value)
        {
            if (value is null) return null;
            foreach (var (find, replace) in replacements)
                value = value.Replace(find, replace, StringComparison.OrdinalIgnoreCase);
            return value;
        }
    }

    // Free text goes into list items and table cells; keep it on one line and out of code-span or table syntax.
    private static string Plain(string? value)
        => (value ?? string.Empty).ReplaceLineEndings(" ").Replace("|", "\\|", StringComparison.Ordinal).Replace("`", "'", StringComparison.Ordinal);

    internal static string ToMarkdown(FileHealthDiagnosticsReport report)
    {
        var md = new StringBuilder();
        md.AppendLine("### Cove file diagnostics");
        md.AppendLine();
        md.AppendLine($"- Cove {Plain(report.CoveVersion)} on {Plain(report.OperatingSystem)}");
        md.AppendLine($"- {Plain(report.FfprobeVersion ?? "FFprobe version unknown")}");
        md.AppendLine($"- Issue: {report.Issue.CheckId} / {report.Issue.Code}{(report.Issue.Imported ? string.Empty : " (not imported)")}");
        var file = report.File;
        md.AppendLine(file.Exists
            ? $"- File: `{Plain(file.Name)}` ({file.MediaKind}), {N(file.SizeBytes ?? 0)} bytes, modified {file.ModifiedAt?.ToString("yyyy-MM-dd HH:mm:ss", Inv)} UTC"
            : $"- File: `{Plain(file.Name)}` ({file.MediaKind}) could not be found, so nothing below was read from it.");
        if (file.ReadError is not null) md.AppendLine($"- Cove could not read the file's structure: {Plain(file.ReadError)}");
        if (file.Path is not null) md.AppendLine($"- Path: `{Plain(file.Path)}`");
        if (!report.IncludesNames) md.AppendLine("- File and folder names are left out.");
        if (report.Issue.Detail is { Length: > 0 } detail) md.AppendLine($"- Recorded: {Plain(detail)}");

        if (report.Verdict is { } verdict)
        {
            md.AppendLine();
            md.AppendLine("#### Verdict now");
            md.AppendLine();
            md.AppendLine($"**{verdict.Status}**{(verdict.Reason is null ? string.Empty : $": {Plain(verdict.Reason)}")}{(verdict.RejectedBy is null ? string.Empty : $" (rejected by the {verdict.RejectedBy} check)")}");
        }

        if (report.Container is { } layout)
        {
            md.AppendLine();
            md.AppendLine($"#### Container layout: {layout.Format}, {N(layout.FileSize)} bytes{(layout.MajorBrand is null ? string.Empty : $", brand `{layout.MajorBrand}`")}");
            md.AppendLine();
            md.AppendLine(layout.Summary);
            md.AppendLine();
            md.AppendLine("| # | Box | Offset | Declared size | Ends at | Missing | Note |");
            md.AppendLine("|---:|---|---:|---:|---:|---:|---|");
            foreach (var box in layout.Boxes)
                md.AppendLine($"| {box.Index} | `{box.Type}` | {N(box.Offset)} | {N(box.DeclaredSize)} | {N(box.End)} | {(box.MissingBytes > 0 ? N(box.MissingBytes) : string.Empty)} | {box.Note} |");
            if (layout.TotalBoxes > layout.Boxes.Count)
                md.AppendLine($"| … | {N(layout.TotalBoxes - layout.Boxes.Count)} more | | | | | |");
        }

        if (report.Ffprobe is { } probe)
        {
            md.AppendLine();
            md.AppendLine($"#### FFprobe: {probe.Status}{(probe.ExitCode is { } code ? $" (exit {code})" : string.Empty)}");
            if (probe.FormatName is not null || probe.Streams.Count > 0 || probe.FormatTags.Count > 0) md.AppendLine();
            if (probe.FormatName is not null)
                md.AppendLine($"- Format: {Plain(probe.FormatName)}{(probe.DurationSeconds is { } duration ? $", {duration.ToString("0.###", Inv)} s" : string.Empty)}{(probe.BitRate is { } rate ? $", {N(rate / 1000)} kb/s" : string.Empty)}");
            foreach (var stream in probe.Streams)
            {
                var parts = new[]
                {
                    stream.Codec, stream.Profile,
                    stream.Width is { } w && stream.Height is { } h ? $"{w}x{h}" : null,
                    stream.PixelFormat, stream.FrameRate is null ? null : $"{stream.FrameRate} fps",
                    stream.SampleRate is { } hz ? $"{hz} Hz" : null, stream.Channels is { } ch ? $"{ch} ch" : null,
                    stream.DurationSeconds is { } d ? $"{d.ToString("0.###", Inv)} s" : null,
                }.Where(part => !string.IsNullOrEmpty(part)).Select(Plain);
                md.AppendLine($"- Stream {stream.Index} ({Plain(stream.Type ?? "unknown")}): {string.Join(", ", parts)}");
            }
            if (probe.FormatTags.Count > 0)
                md.AppendLine($"- Tags: {string.Join(", ", probe.FormatTags.Select(tag => $"{Plain(tag.Key)}={Plain(tag.Value)}"))}");
            if (probe.Errors.Count > 0)
            {
                md.AppendLine();
                md.AppendLine("```text");
                foreach (var line in probe.Errors) md.AppendLine(line.Replace("```", "'''", StringComparison.Ordinal));
                md.AppendLine("```");
            }
        }
        return md.ToString();
    }
}
