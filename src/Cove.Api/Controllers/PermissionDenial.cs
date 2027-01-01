using Cove.Api.Services;
using Cove.Core.Auth;
using Cove.Core.DTOs;
using Microsoft.AspNetCore.Mvc;

namespace Cove.Api.Controllers;

internal static class PermissionDenial
{
    /// <summary>
    /// Records a refusal that depends on the content of the request, and throws the exception that
    /// becomes the 403. Does nothing when no permission is missing.
    /// </summary>
    public static async Task DenyIfMissingAsync(
        this ControllerBase controller,
        IAuditService audit,
        CovePrincipal? principal,
        string message,
        IReadOnlyList<string> missing,
        CancellationToken ct)
    {
        if (missing.Count == 0)
            return;

        await audit.LogAsync(AuditActions.PermissionDeny, AuditOutcomes.Deny, principal,
            "endpoint", controller.ControllerContext.ActionDescriptor.DisplayName,
            new { missing, path = controller.Request.Path.ToString() }, ct);
        throw ForbiddenException.ForMissingPermissions(message, missing);
    }

    /// <summary>
    /// Only someone with all permissions may change whom Cove trusts. Anyone else could turn
    /// authentication off, and would then be the owner.
    /// </summary>
    public static async Task DenyTrustChangeUnlessOwnerAsync(
        this ControllerBase controller,
        ConfigService config,
        SecurityConfigDto security,
        ICurrentPrincipalAccessor principals,
        IAuditService audit,
        CancellationToken ct)
    {
        if (config.ChangesWhoIsTrusted(security) && principals.Current?.Has(Permissions.All) != true)
            await controller.DenyIfMissingAsync(
                audit, principals.Current,
                "Only an owner can turn authentication on or off, or change the trusted hosts, known proxies or default-deny setting.",
                [Permissions.All], ct);
    }
}
