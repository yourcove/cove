using Cove.Core.Interfaces;

namespace Cove.Api.Services.Health;

/// <summary>Reads the File Health section of the live configuration. A check without settings is enabled and shown on videos.</summary>
internal static class FileHealthSettings
{
    public static FileHealthCheckConfig For(CoveConfiguration? config, string checkId)
        => config?.FileHealth.Checks.GetValueOrDefault(checkId) ?? new FileHealthCheckConfig();

    public static bool IsEnabled(CoveConfiguration? config, string checkId) => For(config, checkId).Enabled;

    /// <summary>Checks whose issues are hidden from the File Health page unless asked for: the disabled ones.</summary>
    public static string[] DisabledCheckIds(CoveConfiguration? config, IEnumerable<string> checkIds)
        => KnownIds(config, checkIds).Where(id => !IsEnabled(config, id)).ToArray();

    /// <summary>Checks whose issues must not appear on video cards and video pages.</summary>
    public static string[] HiddenOnVideosCheckIds(CoveConfiguration? config, IEnumerable<string> checkIds)
        => KnownIds(config, checkIds).Where(id => For(config, id) is not { Enabled: true, ShowOnVideos: true }).ToArray();

    // Settings can name checks that are no longer registered (an uninstalled extension); their issues follow the settings too.
    private static IEnumerable<string> KnownIds(CoveConfiguration? config, IEnumerable<string> checkIds)
        => checkIds.Concat(config?.FileHealth.Checks.Keys ?? Enumerable.Empty<string>()).Distinct(StringComparer.Ordinal);
}
