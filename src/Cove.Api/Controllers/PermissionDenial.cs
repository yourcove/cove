using Cove.Core.Auth;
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
}
