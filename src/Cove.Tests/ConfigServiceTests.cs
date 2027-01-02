using System.Text.Json;
using System.Text.Json.Serialization;
using Cove.Api.Services;
using Cove.Core.DTOs;
using Cove.Core.Interfaces;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cove.Tests;

public sealed class ConfigServiceTests
{
    [Fact]
    public async Task VisualSearchMemory_AppliesLiveAndSurvivesAConfigReload()
    {
        var root = Directory.CreateTempSubdirectory("cove-visual-memory-");
        var path = Path.Combine(root.FullName, "cove-config.json");
        try
        {
            var cfg = new CoveConfiguration { VisualSearchMemoryMb = 32 };
            var service = new ConfigService(cfg, NullLogger<ConfigService>.Instance, path);
            await service.SaveConfigAsync(new CoveConfigDto());
            Assert.Equal(32, cfg.VisualSearchMemoryMb);
            var saved = await service.UpdateConfigAsync(dto => dto with { VisualSearchMemoryMb = 48 });
            Assert.Equal(48, cfg.VisualSearchMemoryMb);
            Assert.Equal(48, saved.VisualSearchMemoryMb);
            var reload = new ConfigService(new CoveConfiguration(), NullLogger<ConfigService>.Instance, path);
            await reload.SaveConfigAsync((await reload.LoadSavedConfigAsync())!);
            Assert.Equal(48, reload.GetConfig().VisualSearchMemoryMb);
            var clamped = await service.UpdateConfigAsync(dto => dto with { VisualSearchMemoryMb = int.MaxValue });
            Assert.Equal(CoveConfiguration.VisualSearchMemoryLimitMb, clamped.VisualSearchMemoryMb);
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task UiUpdate_DoesNotReplayStaleNonUiConfiguration()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-config-service-{Guid.NewGuid():N}");
        var configPath = Path.Combine(tempRoot, "cove-config.json");
        var configuration = new CoveConfiguration();
        var service = new ConfigService(
            configuration,
            NullLogger<ConfigService>.Instance,
            configPath);
        using var updaterEntered = new ManualResetEventSlim();
        using var continueUpdate = new ManualResetEventSlim();

        try
        {
            var updateTask = Task.Run(() => service.UpdateUiConfigAsync(ui =>
            {
                updaterEntered.Set();
                if (!continueUpdate.Wait(TimeSpan.FromSeconds(10)))
                    throw new TimeoutException("The concurrent configuration mutation was not released.");
                return ui with { Title = "  Concurrent UI title  " };
            }));

            Assert.True(await Task.Run(() => updaterEntered.Wait(TimeSpan.FromSeconds(10))));
            configuration.Auth.Enabled = true;
            continueUpdate.Set();
            await updateTask;

            var jsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web)
            {
                Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
            };
            var persisted = JsonSerializer.Deserialize<CoveConfigDto>(
                await File.ReadAllTextAsync(configPath, TestContext.Current.CancellationToken),
                jsonOptions);

            Assert.Equal("Concurrent UI title", configuration.Ui.Title);
            Assert.True(configuration.Auth.Enabled);
            Assert.NotNull(persisted);
            Assert.Equal("Concurrent UI title", persisted.Ui.Title);
            Assert.True(persisted.Security.Enabled);
        }
        finally
        {
            continueUpdate.Set();
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task ResearchOrganizedDefault_IsOffUntilItIsSaved()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-config-service-{Guid.NewGuid():N}");
        var configuration = new CoveConfiguration();
        var service = new ConfigService(
            configuration,
            NullLogger<ConfigService>.Instance,
            Path.Combine(tempRoot, "cove-config.json"));

        try
        {
            Assert.False(service.GetConfig().Scraping.IdentifyDefaults.MarkOrganized);

            await service.UpdateConfigAsync(current => current with
            {
                Scraping = current.Scraping with
                {
                    IdentifyDefaults = current.Scraping.IdentifyDefaults with { MarkOrganized = true },
                },
            });

            Assert.True(configuration.Scraping.IdentifyDefaults.MarkOrganized);
            Assert.True(service.GetConfig().Scraping.IdentifyDefaults.MarkOrganized);
            Assert.True((await service.LoadSavedConfigAsync())!.Scraping.IdentifyDefaults.MarkOrganized);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task UiUpdate_PersistsHiddenScrubberSprites()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-config-service-{Guid.NewGuid():N}");
        var configPath = Path.Combine(tempRoot, "cove-config.json");
        var configuration = new CoveConfiguration();
        var service = new ConfigService(
            configuration,
            NullLogger<ConfigService>.Instance,
            configPath);

        try
        {
            Assert.True(configuration.Ui.ShowScrubberSprites);

            await service.UpdateUiConfigAsync(ui => ui with { ShowScrubberSprites = false });

            var persisted = JsonSerializer.Deserialize<CoveConfigDto>(
                await File.ReadAllTextAsync(configPath, TestContext.Current.CancellationToken),
                JsonOptions);
            Assert.False(configuration.Ui.ShowScrubberSprites);
            Assert.NotNull(persisted);
            Assert.False(persisted.Ui.ShowScrubberSprites);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task ConfigUpdate_PersistsAMetadataServersUserAgent()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-config-service-{Guid.NewGuid():N}");
        var configPath = Path.Combine(tempRoot, "cove-config.json");
        var configuration = new CoveConfiguration();
        var service = new ConfigService(
            configuration,
            NullLogger<ConfigService>.Instance,
            configPath);

        try
        {
            var dto = service.GetConfig();
            dto.Scraping.MetadataServers.Add(new MetadataServerDto { Endpoint = "https://metadata.example/graphql", UserAgent = " Custom/1.0 " });
            await service.SaveConfigAsync(dto);

            var persisted = JsonSerializer.Deserialize<CoveConfigDto>(
                await File.ReadAllTextAsync(configPath, TestContext.Current.CancellationToken),
                JsonOptions);
            Assert.Equal("Custom/1.0", Assert.Single(configuration.Scraping.MetadataServers).UserAgent);
            Assert.NotNull(persisted);
            Assert.Equal("Custom/1.0", Assert.Single(persisted.Scraping.MetadataServers).UserAgent);
            Assert.Equal("Custom/1.0", Assert.Single(service.GetConfig().Scraping.MetadataServers).UserAgent);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task UiUpdate_PersistsSfwMode()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-config-service-{Guid.NewGuid():N}");
        var configPath = Path.Combine(tempRoot, "cove-config.json");
        var configuration = new CoveConfiguration();
        var service = new ConfigService(
            configuration,
            NullLogger<ConfigService>.Instance,
            configPath);

        try
        {
            Assert.False(configuration.Ui.SfwMode);

            var updated = await service.UpdateUiConfigAsync(ui => ui with { SfwMode = true });

            var persisted = JsonSerializer.Deserialize<CoveConfigDto>(
                await File.ReadAllTextAsync(configPath, TestContext.Current.CancellationToken),
                JsonOptions);
            Assert.True(updated.SfwMode);
            Assert.True(configuration.Ui.SfwMode);
            Assert.NotNull(persisted);
            Assert.True(persisted.Ui.SfwMode);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task AddMenuItems_AppendsOnlyMissingPagesAndPersists()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-config-service-{Guid.NewGuid():N}");
        var configPath = Path.Combine(tempRoot, "cove-config.json");
        var configuration = new CoveConfiguration();
        configuration.Interface.MenuItems = ["images", "videos", "extension-page"];
        var service = new ConfigService(
            configuration,
            NullLogger<ConfigService>.Instance,
            configPath);

        try
        {
            await service.AddMenuItemsAsync(["Extension-Page", "new-page", " ", "new-page"]);

            var persisted = JsonSerializer.Deserialize<CoveConfigDto>(
                await File.ReadAllTextAsync(configPath, TestContext.Current.CancellationToken),
                JsonOptions);
            Assert.Equal(["images", "videos", "extension-page", "new-page"], configuration.Interface.MenuItems);
            Assert.NotNull(persisted);
            Assert.Equal(["images", "videos", "extension-page", "new-page"], persisted.Interface.MenuItems);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task AddMenuItems_ToUnsetMenu_StartsFromTheDefaults()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-config-service-{Guid.NewGuid():N}");
        var configuration = new CoveConfiguration();
        configuration.Interface.MenuItems = [];
        var service = new ConfigService(
            configuration,
            NullLogger<ConfigService>.Instance,
            Path.Combine(tempRoot, "cove-config.json"));

        try
        {
            await service.AddMenuItemsAsync(["new-page"]);

            Assert.Equal([.. InterfaceConfig.DefaultMenuItems, "new-page"], configuration.Interface.MenuItems);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task AddMenuItems_WithNothingNew_DoesNotRewriteConfig()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-config-service-{Guid.NewGuid():N}");
        var configPath = Path.Combine(tempRoot, "cove-config.json");
        var configuration = new CoveConfiguration();
        configuration.Interface.MenuItems = ["images", "videos"];
        var service = new ConfigService(
            configuration,
            NullLogger<ConfigService>.Instance,
            configPath);

        try
        {
            await service.AddMenuItemsAsync(["videos"]);

            Assert.Equal(["images", "videos"], configuration.Interface.MenuItems);
            Assert.False(File.Exists(configPath));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void SavedConfigWithoutScrubberSpriteSetting_ShowsScrubberSprites()
    {
        // Config files written before the setting existed have no key for it.
        var persisted = JsonSerializer.Deserialize<CoveConfigDto>(
            """{ "ui": { "showAbLoopControls": false } }""",
            JsonOptions);

        Assert.NotNull(persisted);
        Assert.False(persisted.Ui.ShowAbLoopControls);
        Assert.True(persisted.Ui.ShowScrubberSprites);
    }

    [Theory]
    [InlineData(null, 60)] // A settings file or client from before the setting has no key for it.
    [InlineData(0, 0)]
    [InlineData(300, 300)]
    [InlineData(1, 15)]
    [InlineData(-1, 15)]
    [InlineData(int.MaxValue, 3600)]
    public async Task RequestTimeout_IsKeptInRangeAndSaved(int? submitted, int expected)
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-config-service-{Guid.NewGuid():N}");
        var configPath = Path.Combine(tempRoot, "cove-config.json");
        var configuration = new CoveConfiguration { RequestTimeoutSeconds = 60 };
        var service = new ConfigService(configuration, NullLogger<ConfigService>.Instance, configPath);

        try
        {
            await service.UpdateConfigAsync(config => config with { RequestTimeoutSeconds = submitted });

            var persisted = JsonSerializer.Deserialize<CoveConfigDto>(
                await File.ReadAllTextAsync(configPath, TestContext.Current.CancellationToken),
                JsonOptions);
            Assert.Equal(expected, configuration.RequestTimeoutSeconds);
            Assert.Equal(expected, persisted?.RequestTimeoutSeconds);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task UpdateVideoDetailsAfterUpgrade_IsSaved_AndKeptWhenAClientDoesNotKnowIt()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-config-service-{Guid.NewGuid():N}");
        var configPath = Path.Combine(tempRoot, "cove-config.json");
        var configuration = new CoveConfiguration();
        var service = new ConfigService(configuration, NullLogger<ConfigService>.Instance, configPath);

        try
        {
            Assert.True(configuration.UpdateVideoDetailsAfterUpgrade);
            await service.UpdateConfigAsync(config => config with { UpdateVideoDetailsAfterUpgrade = false });
            await service.UpdateConfigAsync(config => config with { UpdateVideoDetailsAfterUpgrade = null });

            var persisted = JsonSerializer.Deserialize<CoveConfigDto>(
                await File.ReadAllTextAsync(configPath, TestContext.Current.CancellationToken),
                JsonOptions);
            Assert.False(configuration.UpdateVideoDetailsAfterUpgrade);
            Assert.Equal(false, persisted?.UpdateVideoDetailsAfterUpgrade);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };
}
