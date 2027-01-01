using System.ComponentModel;
using System.Text.Json.Serialization;

namespace Cove.Core.Auth;

public interface IUserService
{
    Task<bool> OwnerExistsAsync(CancellationToken ct = default);
    Task<UserDto?> FindByUsernameAsync(string username, CancellationToken ct = default);
    Task<UserDto?> GetAsync(int id, CancellationToken ct = default);
    Task<IReadOnlyList<UserDto>> ListAsync(CancellationToken ct = default);
    Task<UserDto> CreateAsync(CreateUserRequest req, CovePrincipal? actor, CancellationToken ct = default);
    Task<UserDto> BootstrapOwnerAsync(string username, string password, CovePrincipal? actor, CancellationToken ct = default);
    Task<UserDto> UpdateAsync(int id, UpdateUserRequest req, CovePrincipal? actor, CancellationToken ct = default);
    Task DeleteAsync(int id, CovePrincipal? actor, CancellationToken ct = default);
    Task ChangePasswordAsync(int userId, string newPassword, CovePrincipal? actor, CancellationToken ct = default);
    Task<bool> VerifyPasswordAsync(int userId, string password, CancellationToken ct = default);
    Task SetRolesAsync(int userId, IEnumerable<string> roleNames, CovePrincipal? actor, CancellationToken ct = default);
    Task<InviteTokenDto> CreateInviteAsync(int userId, string baseUrl, CovePrincipal? actor, CancellationToken ct = default);
    Task<InviteTokenDto> CreatePendingInviteAsync(CreateInviteRequest req, string baseUrl, CovePrincipal? actor, CancellationToken ct = default);
    Task<InviteTokenInfoDto?> GetInviteInfoAsync(string token, CancellationToken ct = default);
    Task<UserDto> RedeemInviteAsync(string token, string password, string? username, CovePrincipal? actor, CancellationToken ct = default);
    Task<SetupTokenDto> CreateSetupTokenAsync(CovePrincipal? actor, CancellationToken ct = default);
    Task<bool> HasSetupTokenAsync(CancellationToken ct = default);
    Task<UserDto> RedeemSetupTokenAsync(string token, string password, string? username, CovePrincipal? actor, CancellationToken ct = default);
    Task<UserUiPreferencesDto?> UpdateUiPreferencesAsync(int userId, UserUiPreferencesDto preferences, CovePrincipal? actor, CancellationToken ct = default);
    Task RecordLoginSuccessAsync(int userId, string? ip, CancellationToken ct = default);
    /// <summary>
    /// Records a sign-in that did not use the password. Unlike <see cref="RecordLoginSuccessAsync"/> it
    /// must keep the failed-login count and lockout, which limit guesses at the password.
    /// The default exists only for older implementations and clears both, so override it.
    /// </summary>
    Task RecordExternalLoginAsync(int userId, string? ip, CancellationToken ct = default)
        => RecordLoginSuccessAsync(userId, ip, ct);
    Task RecordLoginFailureAsync(int userId, CancellationToken ct = default);
    Task UnlockAsync(int userId, CovePrincipal? actor, CancellationToken ct = default);
}

public interface IRoleService
{
    Task<IReadOnlyList<RoleDto>> ListAsync(CancellationToken ct = default);
    Task<RoleDto?> GetAsync(int id, CancellationToken ct = default);
    Task<RoleDto?> GetByNameAsync(string name, CancellationToken ct = default);
    Task<RoleDto> CreateAsync(CreateRoleRequest req, CovePrincipal? actor, CancellationToken ct = default);
    Task<RoleDto> UpdateAsync(int id, UpdateRoleRequest req, CovePrincipal? actor, CancellationToken ct = default);
    Task DeleteAsync(int id, CovePrincipal? actor, CancellationToken ct = default);
    Task SetPermissionsAsync(int roleId, IEnumerable<string> permissions, CovePrincipal? actor, CancellationToken ct = default);
}

public interface ITokenService
{
    Task<TokenPair> IssueForUserAsync(int userId, string? ip, string? userAgent, CancellationToken ct = default);
    Task<TokenPair> RefreshAsync(string refreshToken, string? ip, string? userAgent, CancellationToken ct = default);
    Task RevokeChainAsync(string refreshToken, CancellationToken ct = default);
    Task RevokeAllForUserAsync(int userId, CancellationToken ct = default);

    /// <summary>Resolve a JWT bearer token (or API token) to a CovePrincipal. Returns null if invalid.</summary>
    Task<CovePrincipal?> ResolveAsync(string? authorizationHeader, string? ip, string? userAgent, CancellationToken ct = default);

    Task<ApiTokenIssued> CreateApiTokenAsync(int userId, string name, IEnumerable<string>? scope, DateTime? expiresAt, CovePrincipal? actor, CancellationToken ct = default);
    Task RevokeApiTokenAsync(Guid id, CovePrincipal? actor, CancellationToken ct = default);
    Task<IReadOnlyList<ApiTokenDto>> ListApiTokensAsync(int userId, CancellationToken ct = default);
}

/// <summary>
/// Resolves an already-linked external identity's Cove user to an active principal.
/// The temporary failed-login lockout does not prevent this; a lock without an end time does.
/// Cove remains responsible for local account state, roles, permissions, and content access.
/// </summary>
public interface IExistingUserPrincipalResolver
{
    Task<CovePrincipal?> ResolveExistingUserAsync(
        int userId,
        string? ip,
        string? userAgent,
        CancellationToken ct = default);

    [Obsolete("Username-only external authentication is no longer accepted. Resolve a linked Cove user ID.")]
    Task<CovePrincipal?> ResolveExistingUserAsync(
        string username,
        string? ip,
        string? userAgent,
        CancellationToken ct = default) => Task.FromResult<CovePrincipal?>(null);
}

// ===== DTOs =====

public sealed record UserDto(
    int Id,
    string Username,
    string? DisplayName,
    string? Email,
    bool IsActive,
    bool IsLocked,
    bool IsSystem,
    bool MustChangePassword,
    bool HasPassword,
    DateTime? LastLoginAt,
    string? LastLoginIp,
    DateTime CreatedAt,
    IReadOnlyList<string> Roles,
    UserUiPreferencesDto? UiPreferences)
{
    /// <summary>
    /// Whether the account has a lock without an end time, which also refuses its sessions, API tokens
    /// and external sign-in. <see cref="IsLocked"/> is also true during the temporary failed-login
    /// lockout, which refuses only the password.
    /// </summary>
    [JsonIgnore]
    public bool IsLockedIndefinitely { get; init; }
}

public sealed record UserThemePreferencesDto(
    string? ActiveThemeId,
    IReadOnlyList<string>? ActiveComponentStyles,
    string? ActiveLayoutStyle,
    Dictionary<string, string>? CustomThemeColors,
    Dictionary<string, Dictionary<string, string>>? StyleOptions);

public sealed record UserRatingSystemOptionsDto(
    string? Type,
    string? StarPrecision);

public sealed record UserTrackingPreferencesDto(
    bool? Enabled,
    int? MinViewSeconds,
    double? ViewCompletionRatio,
    int? MinImageDetailViewSeconds,
    int? MinDerivedLikeSessionSeconds,
    int? SessionIdleTimeoutSec,
    int? DwellPositiveSec = null);

public sealed record UserVideosPreferencesDto(
    bool? IncludeCompilationGroups);

public sealed record UserPlaybackPreferencesDto(
    int? SkipSeconds);

public sealed record KeyboardShortcutPresetProvenanceDto(
    string Source,
    string? ProviderId = null,
    string? OriginalPresetId = null);

public sealed record KeyboardShortcutExtensionRequirementDto(
    string Id,
    string? MinimumVersion = null);

public sealed record KeyboardShortcutPresetRequirementsDto(
    IReadOnlyList<KeyboardShortcutExtensionRequirementDto>? Extensions = null);

public sealed record KeyboardShortcutPresetDto(
    int SchemaVersion,
    string Id,
    string Name,
    string UnmappedActions,
    Dictionary<string, string[]> Bindings,
    string? Description = null,
    string? Author = null,
    string? Version = null,
    string? BasePresetId = null,
    KeyboardShortcutPresetRequirementsDto? Requirements = null,
    KeyboardShortcutPresetProvenanceDto? Provenance = null);

public sealed record UserKeyboardShortcutPreferencesDto(
    string? ActivePresetId,
    IReadOnlyList<KeyboardShortcutPresetDto>? PersonalPresets,
    bool? ShowChordHints = null);

// System.Text.Json needs the attribute once the record has a second public constructor.
[method: JsonConstructor]
public sealed record UserUiPreferencesDto(
    UserThemePreferencesDto? Theme,
    UserRatingSystemOptionsDto? RatingSystemOptions,
    UserTrackingPreferencesDto? Tracking,
    UserVideosPreferencesDto? Videos,
    Dictionary<string, string>? KeybindingOverrides,
    UserPlaybackPreferencesDto? Playback = null,
    // JSON blob of the user's customized home page rows (opaque to the server).
    string? HomePageContent = null,
    // Per-list-mode default saved filter, keyed by mode (e.g. "videos") -> opaque filter JSON.
    Dictionary<string, string>? DefaultFilters = null,
    UserKeyboardShortcutPreferencesDto? KeyboardShortcuts = null,
    bool? RenderMarkdown = null)
{
    /// <summary>
    /// Where a detail page's Back button leads: <c>"origin"</c> for the page a run of same-type pages
    /// started from, or <c>"previous"</c> for the page just before. <see langword="null"/> uses the
    /// default, <c>"origin"</c>. An init property rather than a positional parameter, so the primary
    /// constructor and <c>Deconstruct</c> keep the arity extensions were built against.
    /// </summary>
    public string? BackNavigationTarget { get; init; }

    // Binary-compatibility shims for extensions compiled against Cove 1.3, before KeyboardShortcuts and
    // RenderMarkdown were appended to the primary constructor.
    [EditorBrowsable(EditorBrowsableState.Never)]
    public UserUiPreferencesDto(
        UserThemePreferencesDto? Theme,
        UserRatingSystemOptionsDto? RatingSystemOptions,
        UserTrackingPreferencesDto? Tracking,
        UserVideosPreferencesDto? Videos,
        Dictionary<string, string>? KeybindingOverrides,
        UserPlaybackPreferencesDto? Playback,
        string? HomePageContent,
        Dictionary<string, string>? DefaultFilters)
        : this(Theme, RatingSystemOptions, Tracking, Videos, KeybindingOverrides, Playback, HomePageContent, DefaultFilters, null, null)
    {
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public void Deconstruct(
        out UserThemePreferencesDto? Theme,
        out UserRatingSystemOptionsDto? RatingSystemOptions,
        out UserTrackingPreferencesDto? Tracking,
        out UserVideosPreferencesDto? Videos,
        out Dictionary<string, string>? KeybindingOverrides,
        out UserPlaybackPreferencesDto? Playback,
        out string? HomePageContent,
        out Dictionary<string, string>? DefaultFilters)
        => Deconstruct(out Theme, out RatingSystemOptions, out Tracking, out Videos, out KeybindingOverrides, out Playback, out HomePageContent, out DefaultFilters, out _, out _);
}

public sealed record CreateUserRequest(
    string Username,
    string Password,
    string? DisplayName = null,
    string? Email = null,
    IReadOnlyList<string>? Roles = null,
    bool MustChangePassword = false);

public sealed record CreateInviteRequest(
    string? Username = null,
    string? DisplayName = null,
    string? Email = null,
    IReadOnlyList<string>? Roles = null);

public sealed record UpdateUserRequest(
    string? DisplayName = null,
    string? Email = null,
    bool? IsActive = null,
    bool? MustChangePassword = null);

public sealed record RoleDto(
    int Id,
    string Name,
    string? Description,
    bool IsBuiltin,
    bool IsSystem,
    string Source,
    IReadOnlyList<string> Permissions,
    int UserCount);

public sealed record CreateRoleRequest(
    string Name,
    string? Description,
    IReadOnlyList<string> Permissions);

public sealed record UpdateRoleRequest(
    string? Description,
    IReadOnlyList<string>? Permissions);

public sealed record TokenPair(
    string AccessToken,
    string RefreshToken,
    DateTime AccessExpires,
    DateTime RefreshExpires,
    UserDto User);

public sealed record InviteTokenDto(
    string Token,
    string Url,
    DateTime ExpiresAt);

public sealed record InviteTokenInfoDto(
    bool Valid,
    bool UsernameRequired,
    string? Username,
    DateTime ExpiresAt);

public sealed record SetupTokenDto(
    string Token,
    DateTime ExpiresAt);

public sealed class InviteTokenException : Exception
{
    public InviteTokenException(string message) : base(message)
    {
    }
}

public sealed record ApiTokenIssued(
    Guid Id,
    string Name,
    string PlaintextToken,
    string Prefix,
    IReadOnlyList<string>? Scope,
    DateTime CreatedAt,
    DateTime? ExpiresAt);

public sealed record ApiTokenDto(
    Guid Id,
    string Name,
    string Prefix,
    IReadOnlyList<string>? Scope,
    DateTime CreatedAt,
    DateTime? LastUsedAt,
    DateTime? ExpiresAt);

public sealed record AuditEventDto(
    long Id,
    DateTime OccurredAt,
    int? ActorUserId,
    string? ActorUsername,
    string ActorKind,
    string? Ip,
    string? UserAgent,
    string Action,
    string? TargetKind,
    string? TargetId,
    string Outcome,
    string? Detail);

public sealed record MeResponse(
    UserDto User,
    IReadOnlyList<string> Permissions);
