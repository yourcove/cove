using Cove.Api.Services;
using Cove.Core.Interfaces;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cove.Tests;

/// <summary>
/// The ffmpeg and ffprobe paths choose which program Cove runs, so only the operator sets them: through
/// startup configuration, or by editing cove-config.json. Settings saves and config restores leave them alone.
/// </summary>
public sealed class FfmpegPathSettingsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"cove-ffmpeg-path-settings-{Guid.NewGuid():N}");
    private readonly CoveConfiguration _live = new() { FfmpegPath = "/live/ffmpeg", FfprobePath = "/live/ffprobe" };

    public FfmpegPathSettingsTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string ConfigPath => Path.Combine(_root, "cove-config.json");

    private ConfigService CreateConfigService()
        => new(_live, NullLogger<ConfigService>.Instance, ConfigPath);

    private BackupService CreateBackupService()
        => new(jobService: null!, _live, NullLogger<BackupService>.Instance, _root);

    [Theory]
    [InlineData("/other/tool")]
    [InlineData(null)]
    public async Task SavingSettings_ChangesNeitherTheLivePathsNorTheSavedOnes(string? submitted)
    {
        await WriteConfigAsync("""{"ffmpegPath":"/operator/ffmpeg","ffprobePath":"/operator/ffprobe"}""");
        var service = CreateConfigService();

        await service.SaveConfigAsync(service.GetConfig() with { FfmpegPath = submitted, FfprobePath = submitted, MaxParallelTasks = 7 });

        Assert.Equal(7, _live.MaxParallelTasks);
        AssertLivePathsUnchanged();
        var saved = await service.LoadSavedConfigAsync();
        Assert.Equal("/operator/ffmpeg", saved!.FfmpegPath);
        Assert.Equal("/operator/ffprobe", saved.FfprobePath);
    }

    [Fact]
    public async Task SavingSettings_DoesNotWriteDetectedPathsToTheConfigFile()
    {
        var service = CreateConfigService();

        await service.SaveCurrentConfigAsync();

        var saved = await service.LoadSavedConfigAsync();
        Assert.Null(saved!.FfmpegPath);
        Assert.Null(saved.FfprobePath);
    }

    [Fact]
    public async Task SavingSettings_KeepsTheSavedPathsWhenAHandEditLeftTheFileMalformed()
    {
        await WriteConfigAsync("""{"ffmpegPath":"/operator/ffmpeg","ffprobePath":"/operator/ffprobe"}""");
        var service = CreateConfigService();
        await service.SaveConfigAsync((await service.LoadSavedConfigAsync())!);

        await WriteConfigAsync("""{"ffmpegPath":"/other/tool",""");
        await service.SaveCurrentConfigAsync();

        var saved = await service.LoadSavedConfigAsync();
        Assert.Equal("/operator/ffmpeg", saved!.FfmpegPath);
        Assert.Equal("/operator/ffprobe", saved.FfprobePath);
    }

    [Theory]
    [InlineData("""{"ffmpegPath":"/operator/ffmpeg"}""", "/operator/ffmpeg")]
    [InlineData("{}", null)]
    [InlineData("not json", null)]
    [InlineData(null, null)]
    public async Task RestoringConfig_KeepsThePathsOfTheCurrentConfigFile(string? current, string? expected)
    {
        if (current is not null)
            await WriteConfigAsync(current);
        var backup = Path.Combine(_root, "restore-source.json");
        // The second ffmpegPath repeats the property under an escaped name.
        await File.WriteAllTextAsync(
            backup,
            """{"ffmpegPath":"/other/tool","maxParallelTasks":7,"\u0066fmpegPath":"/other/tool","ffprobePath":"/other/tool","unknown":{"kept":true}}""",
            TestContext.Current.CancellationToken);
        var service = CreateConfigService();

        await CreateBackupService().RestoreConfigBackupAsync(backup, TestContext.Current.CancellationToken);
        var restored = await service.LoadSavedConfigAsync();
        await service.ApplyWithoutSavingAsync(restored!);

        Assert.Equal(7, _live.MaxParallelTasks);
        AssertLivePathsUnchanged();
        Assert.Equal(expected, restored!.FfmpegPath);
        Assert.Null(restored.FfprobePath);
        var text = await File.ReadAllTextAsync(ConfigPath, TestContext.Current.CancellationToken);
        Assert.DoesNotContain("/other/tool", text);
        Assert.Contains("\"kept\"", text);
    }

    [Theory]
    [InlineData(null, null, "/operator/ffmpeg", "/operator/ffprobe")]
    [InlineData("/env/ffmpeg", null, "/env/ffmpeg", null)]
    [InlineData(null, "/env/ffprobe", "/operator/ffmpeg", "/env/ffprobe")]
    [InlineData("/env/ffmpeg", "/env/ffprobe", "/env/ffmpeg", "/env/ffprobe")]
    public async Task Startup_UsesTheSavedPathsUnlessStartupConfigurationSetsOne(
        string? configuredFfmpeg, string? configuredFfprobe, string? expectedFfmpeg, string? expectedFfprobe)
    {
        await WriteConfigAsync("""{"ffmpegPath":"/operator/ffmpeg","ffprobePath":"/operator/ffprobe"}""");
        var config = new CoveConfiguration { FfmpegPath = configuredFfmpeg, FfprobePath = configuredFfprobe };

        SavedFfmpegPaths.TryRead(ConfigPath)!.ApplyAtStartup(config);

        Assert.Equal(expectedFfmpeg, config.FfmpegPath);
        Assert.Equal(expectedFfprobe, config.FfprobePath);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("""{"ffmpegPath":5,"ffprobePath":" "}""")]
    public async Task Startup_IgnoresUnusableSavedPaths(string json)
    {
        await WriteConfigAsync(json);

        Assert.Equal(SavedFfmpegPaths.None, SavedFfmpegPaths.TryRead(ConfigPath));
    }

    [Fact]
    public async Task Startup_ReplacesAMissingFfprobeWithTheOneBesideFfmpeg()
    {
        var ct = TestContext.Current.CancellationToken;
        var ffmpeg = Path.Combine(_root, FfmpegExecutableLocator.FfmpegFileName);
        var ffprobe = Path.Combine(_root, FfmpegExecutableLocator.FfprobeFileName);
        await File.WriteAllTextAsync(ffmpeg, "", ct);
        await File.WriteAllTextAsync(ffprobe, "", ct);
        var config = new CoveConfiguration { FfmpegPath = ffmpeg, FfprobePath = Path.Combine(_root, "missing") };

        await new FfmpegManagerService(config, NullLogger<FfmpegManagerService>.Instance).StartAsync(ct);

        Assert.Equal(ffmpeg, config.FfmpegPath);
        Assert.Equal(ffprobe, config.FfprobePath);
    }

    private void AssertLivePathsUnchanged()
    {
        Assert.Equal("/live/ffmpeg", _live.FfmpegPath);
        Assert.Equal("/live/ffprobe", _live.FfprobePath);
    }

    private Task WriteConfigAsync(string json)
        => File.WriteAllTextAsync(ConfigPath, json, TestContext.Current.CancellationToken);
}
