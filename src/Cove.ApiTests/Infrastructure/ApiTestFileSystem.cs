using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Cove.Api.Services;
using Microsoft.Data.Sqlite;

namespace Cove.ApiTests.Infrastructure;

public sealed class ApiTestFileSystem
{
    private static readonly string[] EmptyStashTables =
    [
        "scenes",
        "performers",
        "tags",
        "studios",
        "groups",
        "images",
        "galleries",
    ];

    private const string ImportableEmptyStashSchema = """
        CREATE TABLE blobs (checksum TEXT NOT NULL, blob BLOB);
        CREATE TABLE folders (
            id INTEGER PRIMARY KEY,
            path TEXT NOT NULL,
            parent_folder_id INTEGER,
            mod_time TEXT NOT NULL,
            created_at TEXT NOT NULL
        );
        CREATE TABLE studios (
            id INTEGER PRIMARY KEY,
            name TEXT NOT NULL,
            parent_id INTEGER,
            details TEXT,
            rating INTEGER,
            favorite INTEGER NOT NULL,
            image_blob TEXT,
            created_at TEXT NOT NULL,
            updated_at TEXT NOT NULL
        );
        CREATE TABLE tags (
            id INTEGER PRIMARY KEY,
            name TEXT NOT NULL,
            sort_name TEXT,
            description TEXT,
            favorite INTEGER NOT NULL,
            image_blob TEXT,
            created_at TEXT NOT NULL,
            updated_at TEXT NOT NULL
        );
        CREATE TABLE performers (
            id INTEGER PRIMARY KEY,
            name TEXT NOT NULL,
            disambiguation TEXT,
            gender TEXT,
            birthdate TEXT,
            ethnicity TEXT,
            country TEXT,
            eye_color TEXT,
            hair_color TEXT,
            height INTEGER,
            weight INTEGER,
            measurements TEXT,
            fake_tits TEXT,
            penis_length REAL,
            circumcised TEXT,
            death_date TEXT,
            tattoos TEXT,
            piercings TEXT,
            favorite INTEGER NOT NULL,
            rating INTEGER,
            details TEXT,
            image_blob TEXT,
            created_at TEXT NOT NULL,
            updated_at TEXT NOT NULL
        );
        CREATE TABLE groups (
            id INTEGER PRIMARY KEY,
            name TEXT NOT NULL,
            aliases TEXT,
            duration INTEGER,
            date TEXT,
            rating INTEGER,
            studio_id INTEGER,
            director TEXT,
            description TEXT
        );
        CREATE TABLE scenes (
            id INTEGER PRIMARY KEY,
            title TEXT,
            details TEXT,
            date TEXT,
            rating INTEGER,
            studio_id INTEGER,
            organized INTEGER NOT NULL,
            code TEXT,
            director TEXT,
            resume_time REAL NOT NULL,
            play_duration REAL NOT NULL,
            created_at TEXT NOT NULL,
            updated_at TEXT NOT NULL
        );
        CREATE TABLE groups_scenes (scene_id INTEGER NOT NULL, group_id INTEGER NOT NULL, scene_index INTEGER);
        CREATE TABLE scenes_files (scene_id INTEGER NOT NULL, file_id INTEGER NOT NULL, [primary] INTEGER NOT NULL);
        CREATE TABLE files (
            id INTEGER PRIMARY KEY,
            basename TEXT NOT NULL,
            parent_folder_id INTEGER NOT NULL,
            size INTEGER NOT NULL,
            mod_time TEXT NOT NULL,
            created_at TEXT NOT NULL
        );
        CREATE TABLE video_files (
            file_id INTEGER PRIMARY KEY,
            duration REAL NOT NULL,
            video_codec TEXT NOT NULL,
            format TEXT NOT NULL,
            audio_codec TEXT NOT NULL,
            width INTEGER NOT NULL,
            height INTEGER NOT NULL,
            frame_rate REAL NOT NULL,
            bit_rate INTEGER NOT NULL
        );
        CREATE TABLE files_fingerprints (file_id INTEGER NOT NULL, type TEXT NOT NULL, fingerprint);
        """;

    internal ApiTestFileSystem(string libraryPath, string generatedPath)
    {
        LibraryPath = libraryPath;
        GeneratedPath = generatedPath;
    }

    public string LibraryPath { get; }

    public string GeneratedPath { get; }

    internal void Reset()
    {
        ResetDirectory(LibraryPath);
        WriteLibraryPlaceholder(LibraryPath);

        // Generated artifacts are mutable test state too. Clear them between cases so a live-id
        // artifact from one database generation cannot look orphaned after the next database reset.
        ResetDirectory(GeneratedPath);
    }

    public string CreateTextFile(string contents)
    {
        var path = Path.Combine(LibraryPath, $"api-test-{Guid.NewGuid():N}.txt");
        File.WriteAllText(path, contents);
        return path;
    }

    public string CreateLibraryFile(string fileName, byte[] contents)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        ArgumentNullException.ThrowIfNull(contents);
        if (!string.Equals(Path.GetFileName(fileName), fileName, StringComparison.Ordinal))
            throw new ArgumentOutOfRangeException(nameof(fileName), "API test media files must use a leaf filename under the library root.");

        var path = Path.Combine(LibraryPath, fileName);
        File.WriteAllBytes(path, contents);
        return path;
    }

    public async Task<string> CreateSyntheticVideoAsync(
        string ffmpegPath,
        string fileName,
        int width,
        int height,
        double durationSeconds,
        string color,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ffmpegPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        ArgumentException.ThrowIfNullOrWhiteSpace(color);
        if (!string.Equals(Path.GetFileName(fileName), fileName, StringComparison.Ordinal)
            || !string.Equals(Path.GetExtension(fileName), ".mp4", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentOutOfRangeException(nameof(fileName), "Synthetic videos must use a leaf .mp4 filename under the library root.");
        if (width <= 0 || height <= 0 || width % 2 != 0 || height % 2 != 0)
            throw new ArgumentOutOfRangeException(nameof(width), "Synthetic video dimensions must be positive even numbers.");
        if (!double.IsFinite(durationSeconds) || durationSeconds <= 0)
            throw new ArgumentOutOfRangeException(nameof(durationSeconds), "Synthetic video duration must be finite and positive.");
        if (color.Any(character => !char.IsAsciiLetter(character)))
            throw new ArgumentOutOfRangeException(nameof(color), "Synthetic video colors must use a named ASCII color.");

        if (!File.Exists(ffmpegPath))
            throw new FileNotFoundException("The Cove host's resolved FFmpeg executable was not found.", ffmpegPath);
        var path = Path.Combine(LibraryPath, fileName);
        var duration = durationSeconds.ToString("0.###", CultureInfo.InvariantCulture);
        await RunMediaToolAsync(ffmpegPath, "the synthetic API-test video",
        [
            "-nostdin",
            "-hide_banner",
            "-loglevel", "error",
            "-y",
            "-f", "lavfi",
            "-i", $"color=c={color}:s={width}x{height}:r=10:d={duration}",
            "-threads", "1",
            "-c:v", "libx264",
            "-pix_fmt", "yuv420p",
            "-movflags", "+faststart",
            "-an",
            path,
        ], cancellationToken);
        RequireNonEmptyOutput(path, "the synthetic API-test video");

        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-1));
        return path;
    }

    /// <summary>
    /// Creates a two-second video with a chapter, an English and a French subtitle track, in the container its
    /// name gives. In MP4 the chapter becomes a text track of its own, which ffprobe can take for subtitles.
    /// </summary>
    public async Task<string> CreateSubtitledVideoAsync(string ffmpegPath, string fileName, CancellationToken cancellationToken = default)
    {
        var path = Path.Combine(LibraryPath, fileName);
        var sources = Directory.CreateTempSubdirectory("cove-subtitles-");
        try
        {
            var english = Path.Combine(sources.FullName, "english.srt");
            var french = Path.Combine(sources.FullName, "french.srt");
            var chapters = Path.Combine(sources.FullName, "chapters.txt");
            await File.WriteAllTextAsync(english, "1\n00:00:00,500 --> 00:00:01,500\nGood evening\n", cancellationToken);
            await File.WriteAllTextAsync(french, "1\n00:00:00,500 --> 00:00:01,500\nBonsoir\n", cancellationToken);
            await File.WriteAllTextAsync(chapters, ";FFMETADATA1\n[CHAPTER]\nTIMEBASE=1/1000\nSTART=0\nEND=2000\ntitle=Opening\n", cancellationToken);
            await RunMediaToolAsync(ffmpegPath, "the subtitled API-test video",
            [
                "-nostdin", "-hide_banner", "-loglevel", "error", "-y",
                "-f", "lavfi", "-i", "color=c=blue:s=160x120:r=10:d=2",
                "-i", english, "-i", french, "-i", chapters,
                "-map", "0:v", "-map", "1:s", "-map", "2:s", "-map_metadata", "3", "-map_chapters", "3",
                "-metadata:s:s:0", "language=eng", "-metadata:s:s:1", "language=fre",
                "-threads", "1", "-c:v", "libx264", "-pix_fmt", "yuv420p",
                "-c:s", Path.GetExtension(fileName) == ".mp4" ? "mov_text" : "subrip",
                path,
            ], cancellationToken);
        }
        finally
        {
            sources.Delete(recursive: true);
        }
        RequireNonEmptyOutput(path, "the subtitled API-test video");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-1));
        return path;
    }

    /// <summary>Creates a two-second video with an English and a French audio track, in the container its name gives.</summary>
    public async Task<string> CreateMultiAudioVideoAsync(string ffmpegPath, string fileName, CancellationToken cancellationToken = default)
    {
        var path = Path.Combine(LibraryPath, fileName);
        await RunMediaToolAsync(ffmpegPath, "the multi-audio API-test video",
        [
            "-nostdin", "-hide_banner", "-loglevel", "error", "-y",
            "-f", "lavfi", "-i", "color=c=blue:s=160x120:r=10:d=2",
            "-f", "lavfi", "-i", "sine=frequency=400:duration=2",
            "-f", "lavfi", "-i", "sine=frequency=1000:duration=2",
            "-map", "0:v", "-map", "1:a", "-map", "2:a",
            "-metadata:s:a:0", "language=eng", "-metadata:s:a:1", "language=fre",
            "-threads", "1", "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac",
            path,
        ], cancellationToken);
        RequireNonEmptyOutput(path, "the multi-audio API-test video");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-1));
        return path;
    }

    /// <summary>
    /// Creates a synthetic video carrying a display-matrix rotation, the way a phone records portrait
    /// footage: the coded frame stays <paramref name="width"/>x<paramref name="height"/> and a matrix
    /// says to turn it. The rotation is applied by remuxing, because ffmpeg silently ignores
    /// <c>-metadata:s:v:0 rotate=</c>, and the result is re-probed so a fixture that lost its
    /// rotation fails here instead of quietly weakening the test that uses it.
    /// </summary>
    public async Task<string> CreateRotatedSyntheticVideoAsync(
        string ffmpegPath,
        string ffprobePath,
        string fileName,
        int width,
        int height,
        int rotationDegrees,
        double durationSeconds,
        string color,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ffprobePath);
        if (rotationDegrees is not (90 or 180 or 270))
            throw new ArgumentOutOfRangeException(nameof(rotationDegrees), "Display-matrix fixtures use a quarter or half turn.");

        var uprightName = $"upright-{fileName}";
        var uprightPath = await CreateSyntheticVideoAsync(ffmpegPath, uprightName, width, height, durationSeconds, color, cancellationToken);

        var path = Path.Combine(LibraryPath, fileName);
        await RunMediaToolAsync(ffmpegPath, "the rotated API-test video",
        [
            "-nostdin", "-hide_banner", "-loglevel", "error", "-y",
            // An input option: it rewrites the display matrix while copying the encoded frames, so
            // the pixels are untouched and only the rotation metadata differs from the source.
            "-display_rotation", rotationDegrees.ToString(CultureInfo.InvariantCulture),
            "-i", uprightPath,
            "-c", "copy",
            path,
        ], cancellationToken);
        RequireNonEmptyOutput(path, "the rotated API-test video");

        File.Delete(uprightPath);
        await AssertRotationLandedAsync(ffprobePath, path, rotationDegrees, cancellationToken);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-1));
        return path;
    }

    private static async Task AssertRotationLandedAsync(
        string ffprobePath,
        string path,
        int rotationDegrees,
        CancellationToken cancellationToken)
    {
        var json = await RunMediaToolAsync(ffprobePath, "the rotated API-test video",
            ["-v", "error", "-print_format", "json", "-show_streams", path],
            cancellationToken,
            captureStandardOutput: true);

        using var document = JsonDocument.Parse(json);
        var rotations = document.RootElement.GetProperty("streams").EnumerateArray()
            .Where(stream => stream.TryGetProperty("codec_type", out var type) && type.GetString() == "video")
            .SelectMany(stream => stream.TryGetProperty("side_data_list", out var list) && list.ValueKind == JsonValueKind.Array
                ? list.EnumerateArray()
                : Enumerable.Empty<JsonElement>())
            .Where(sideData => sideData.TryGetProperty("rotation", out _))
            .Select(sideData => Math.Abs(sideData.GetProperty("rotation").GetDouble()) % 360)
            .ToArray();

        // ffprobe reports a quarter turn signed, so 270 comes back as -90.
        var expected = Math.Abs(rotationDegrees) % 360 is 270 ? 90 : Math.Abs(rotationDegrees) % 360;
        if (!rotations.Contains(expected))
        {
            throw new InvalidOperationException(
                $"The rotated fixture '{Path.GetFileName(path)}' does not carry a {rotationDegrees} degree display matrix "
                + $"(ffprobe reported [{string.Join(", ", rotations)}]). The fixture would have tested nothing.");
        }
    }

    /// <summary>
    /// Runs ffmpeg or ffprobe with a bounded lifetime, reusing the host's own environment setup so the
    /// fixtures resolve shared libraries exactly as Cove does rather than repeating that knowledge here.
    /// </summary>
    private static async Task<string> RunMediaToolAsync(
        string executablePath,
        string description,
        string[] arguments,
        CancellationToken cancellationToken,
        bool captureStandardOutput = false)
    {
        if (!File.Exists(executablePath))
            throw new FileNotFoundException("The Cove host's resolved FFmpeg executable was not found.", executablePath);

        var startInfo = new ProcessStartInfo
        {
            FileName = executablePath,
            RedirectStandardOutput = captureStandardOutput,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        FfmpegProcessEnvironment.Apply(startInfo, executablePath);
        foreach (var argument in arguments)
            startInfo.ArgumentList.Add(argument);

        var tool = Path.GetFileNameWithoutExtension(executablePath);
        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException($"{tool} could not be started for {description}.");
        var standardOutput = captureStandardOutput ? process.StandardOutput.ReadToEndAsync(cancellationToken) : Task.FromResult(string.Empty);
        var standardError = process.StandardError.ReadToEndAsync(cancellationToken);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            throw new TimeoutException($"{tool} did not finish {description} within 20 seconds.");
        }

        var error = await standardError;
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"{tool} failed on {description} (exit {process.ExitCode}): {error}");

        return await standardOutput;
    }

    private static void RequireNonEmptyOutput(string path, string description)
    {
        if (!File.Exists(path) || new FileInfo(path).Length == 0)
            throw new InvalidOperationException($"FFmpeg produced no output for {description}.");
    }

    public string CreateLibraryDirectory(string relativePath)
    {
        var path = ResolveLibraryChildPath(relativePath, nameof(relativePath));
        Directory.CreateDirectory(path);
        return path;
    }

    public string CreateLibraryNestedFile(string relativePath, byte[] contents)
    {
        ArgumentNullException.ThrowIfNull(contents);
        var path = ResolveLibraryChildPath(relativePath, nameof(relativePath));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, contents);
        return path;
    }

    public string CreateGalleryArchive(string fileName, string imageFileName, byte[] imageContents)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        ArgumentException.ThrowIfNullOrWhiteSpace(imageFileName);
        ArgumentNullException.ThrowIfNull(imageContents);
        if (!string.Equals(Path.GetFileName(fileName), fileName, StringComparison.Ordinal)
            || !string.Equals(Path.GetExtension(fileName), ".zip", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentOutOfRangeException(nameof(fileName), "Gallery test archives must use a leaf .zip filename under the library root.");
        if (!string.Equals(Path.GetFileName(imageFileName), imageFileName, StringComparison.Ordinal))
            throw new ArgumentOutOfRangeException(nameof(imageFileName), "Gallery archive entries must use a leaf filename.");

        var path = Path.Combine(LibraryPath, fileName);
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        var entry = archive.CreateEntry(imageFileName, CompressionLevel.NoCompression);
        entry.LastWriteTime = DateTimeOffset.UtcNow.AddMinutes(-1);
        using var entryStream = entry.Open();
        entryStream.Write(imageContents);
        return path;
    }

    public void DeleteLibraryFile(string path)
        => File.Delete(ResolveLibraryExistingPath(path, nameof(path)));

    public bool LibraryFileExists(string path)
        => File.Exists(ResolveLibraryExistingPath(path, nameof(path)));

    public void ReplaceLibraryFile(string path, byte[] contents)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(contents);
        var fullPath = Path.GetFullPath(path);
        var libraryRoot = Path.GetFullPath(LibraryPath) + Path.DirectorySeparatorChar;
        if (!fullPath.StartsWith(libraryRoot, StringComparison.Ordinal)
            || !string.Equals(Path.GetDirectoryName(fullPath), Path.GetFullPath(LibraryPath), StringComparison.Ordinal))
            throw new ArgumentOutOfRangeException(nameof(path), "API test media files must stay directly under the library root.");

        File.WriteAllBytes(fullPath, contents);
    }

    public string CreateVideoScreenshot(int videoId, double seconds, byte[] contents)
        => CreateGeneratedFile(
            Path.Combine("screenshots", GetVideoBucket(videoId), $"{videoId}_t{(long)Math.Round(seconds * 1000, MidpointRounding.AwayFromZero)}ms.jpg"),
            contents);

    public string CreateVideoSegmentPreview(int videoId, double seconds, byte[] contents)
        => CreateGeneratedFile(
            Path.Combine("segment-previews", GetVideoBucket(videoId), $"{videoId}_t{(int)seconds}.webp"),
            contents);

    public string CreateVideoPreview(int videoId, byte[] contents)
        => CreateGeneratedFile(
            Path.Combine("previews", GetVideoBucket(videoId), $"{videoId}.mp4"),
            contents);

    public string CreateVideoVrCard(int videoId, byte[] contents)
        => CreateGeneratedFile(
            Path.Combine("vr-cards", GetVideoBucket(videoId), $"{videoId}.jpg"),
            contents);

    public string CreateVideoVrPreview(int videoId, byte[] contents)
        => CreateGeneratedFile(
            Path.Combine("vr-previews", GetVideoBucket(videoId), $"{videoId}.mp4"),
            contents);

    public string CreateVideoSprite(int videoId, byte[] contents)
        => CreateGeneratedFile(
            Path.Combine("vtt", GetVideoBucket(videoId), $"{videoId}_sprite.jpg"),
            contents);

    public string CreateVideoSpriteVtt(int videoId, string contents)
        => CreateGeneratedFile(
            Path.Combine("vtt", GetVideoBucket(videoId), $"{videoId}_thumbs.vtt"),
            System.Text.Encoding.UTF8.GetBytes(contents));

    public string CreatePcmWaveFile(string fileName, int sampleFrames, int sampleRate = 8_000)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        if (!string.Equals(Path.GetFileName(fileName), fileName, StringComparison.Ordinal))
            throw new ArgumentOutOfRangeException(nameof(fileName), "PCM wave test files must use a leaf filename under the library root.");
        if (!string.Equals(Path.GetExtension(fileName), ".wav", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentOutOfRangeException(nameof(fileName), "PCM wave test files must use the .wav extension.");

        var path = Path.Combine(LibraryPath, fileName);
        WritePcmWaveFile(path, sampleFrames, sampleRate);
        return path;
    }

    public void ReplacePcmWaveFile(string path, int sampleFrames, int sampleRate = 8_000)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!Path.GetFullPath(path).StartsWith(Path.GetFullPath(LibraryPath) + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new ArgumentOutOfRangeException(nameof(path), "PCM wave test files must stay under the library root.");

        WritePcmWaveFile(path, sampleFrames, sampleRate);
    }

    public string CreateGeneratedFile(string relativePath, byte[] contents)
    {
        var path = Path.GetFullPath(Path.Combine(GeneratedPath, relativePath));
        var relative = Path.GetRelativePath(GeneratedPath, path);
        if (relative == ".." || relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            throw new ArgumentOutOfRangeException(nameof(relativePath), "Generated test files must stay under the generated root.");

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, contents);
        return path;
    }

    public async Task<string> CreateEmptyStashDatabaseAsync(
        CancellationToken cancellationToken = default)
    {
        var path = Path.Combine(LibraryPath, $"stash-{Guid.NewGuid():N}.sqlite");
        var connectionString = new SqliteConnectionStringBuilder { DataSource = path }.ToString();
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(cancellationToken);

        foreach (var table in EmptyStashTables)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = $"CREATE TABLE \"{table}\" (\"id\" INTEGER PRIMARY KEY);";
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        return path;
    }

    public async Task<string> CreateImportableEmptyStashDatabaseAsync(
        CancellationToken cancellationToken = default)
    {
        var path = Path.Combine(LibraryPath, $"stash-import-{Guid.NewGuid():N}.sqlite");
        var connectionString = new SqliteConnectionStringBuilder { DataSource = path }.ToString();
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = ImportableEmptyStashSchema;
        await command.ExecuteNonQueryAsync(cancellationToken);
        return path;
    }

    /// <summary>
    /// An empty library folder counts as unreachable (an unmounted drive), so clean and File Health would skip the
    /// records of a test that deletes the only file in it. The placeholder is not media, so scans ignore it.
    /// </summary>
    internal static void WriteLibraryPlaceholder(string libraryPath)
        => File.WriteAllText(Path.Combine(libraryPath, ".api-test-library"), "placeholder");

    private static void ResetDirectory(string path)
    {
        Directory.CreateDirectory(path);
        foreach (var file in Directory.EnumerateFiles(path))
            File.Delete(file);
        foreach (var directory in Directory.EnumerateDirectories(path))
            Directory.Delete(directory, recursive: true);
    }

    private static string GetVideoBucket(int videoId)
        => Convert.ToHexStringLower(SHA256.HashData(BitConverter.GetBytes(videoId)))[..2];

    private string ResolveLibraryChildPath(string relativePath, string parameterName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(relativePath, parameterName);
        if (Path.IsPathFullyQualified(relativePath))
            throw new ArgumentOutOfRangeException(parameterName, "API test library paths must be relative to the disposable library root.");

        return ResolveLibraryPath(Path.Combine(LibraryPath, relativePath), parameterName);
    }

    private string ResolveLibraryExistingPath(string path, string parameterName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path, parameterName);
        return ResolveLibraryPath(path, parameterName);
    }

    private string ResolveLibraryPath(string path, string parameterName)
    {
        var root = Path.GetFullPath(LibraryPath);
        var fullPath = Path.GetFullPath(path);
        var rootWithSeparator = root.EndsWith(Path.DirectorySeparatorChar)
            ? root
            : root + Path.DirectorySeparatorChar;
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        if (!fullPath.StartsWith(rootWithSeparator, comparison))
            throw new ArgumentOutOfRangeException(parameterName, "API test filesystem paths must stay under the disposable library root.");

        return fullPath;
    }

    private static void WritePcmWaveFile(string path, int sampleFrames, int sampleRate)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleFrames);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);

        const short channels = 1;
        const short bitsPerSample = 16;
        const int headerLength = 44;
        var dataLength = checked(sampleFrames * channels * (bitsPerSample / 8));
        var bytes = new byte[checked(headerLength + dataLength)];
        var header = bytes.AsSpan();
        "RIFF"u8.CopyTo(header);
        BinaryPrimitives.WriteInt32LittleEndian(header.Slice(4), bytes.Length - 8);
        "WAVEfmt "u8.CopyTo(header.Slice(8));
        BinaryPrimitives.WriteInt32LittleEndian(header.Slice(16), 16);
        BinaryPrimitives.WriteInt16LittleEndian(header.Slice(20), 1);
        BinaryPrimitives.WriteInt16LittleEndian(header.Slice(22), channels);
        BinaryPrimitives.WriteInt32LittleEndian(header.Slice(24), sampleRate);
        var blockAlign = checked((short)(channels * (bitsPerSample / 8)));
        BinaryPrimitives.WriteInt32LittleEndian(header.Slice(28), checked(sampleRate * blockAlign));
        BinaryPrimitives.WriteInt16LittleEndian(header.Slice(32), blockAlign);
        BinaryPrimitives.WriteInt16LittleEndian(header.Slice(34), bitsPerSample);
        "data"u8.CopyTo(header.Slice(36));
        BinaryPrimitives.WriteInt32LittleEndian(header.Slice(40), dataLength);

        File.WriteAllBytes(path, bytes);
    }
}
