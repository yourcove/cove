using Cove.Core.Auth;
using Cove.Data.Auth;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Cove.Api.Middleware;

/// <summary>
/// Maps <see cref="ForbiddenException"/> / <see cref="UnauthorizedException"/> thrown
/// from service methods into clean 403 / 401 responses, and <see cref="UnknownRoleException"/>
/// and <see cref="SuperuserRoleException"/> into a 400, and <see cref="LastOwnerException"/> into a 409.
/// </summary>
public sealed class AuthExceptionFilter : IExceptionFilter
{
    public void OnException(ExceptionContext context)
    {
        switch (context.Exception)
        {
            case ForbiddenException fe:
                context.Result = new ObjectResult(new
                {
                    code = "FORBIDDEN",
                    message = fe.Message,
                    missing = fe.MissingPermissions.Count == 0 ? null : fe.MissingPermissions.ToArray(),
                })
                { StatusCode = StatusCodes.Status403Forbidden };
                context.ExceptionHandled = true;
                break;
            case UnauthorizedException ue:
                context.Result = new ObjectResult(new { code = "UNAUTHORIZED", message = ue.Message })
                { StatusCode = StatusCodes.Status401Unauthorized };
                context.ExceptionHandled = true;
                break;
            case SuperuserRoleException superuserRole:
                context.Result = new BadRequestObjectResult(new { code = "OWNER_ONLY_PERMISSION", message = superuserRole.Message });
                context.ExceptionHandled = true;
                break;
            case LastOwnerException lastOwner:
                context.Result = new ConflictObjectResult(new { code = "LAST_OWNER", message = lastOwner.Message });
                context.ExceptionHandled = true;
                break;
            case EmptyBuiltinRoleException emptyRole:
                context.Result = new BadRequestObjectResult(new { code = "BUILTIN_ROLE_EMPTY", message = emptyRole.Message });
                context.ExceptionHandled = true;
                break;
            case UnknownRoleException unknownRole:
                context.Result = new BadRequestObjectResult(new { code = "UNKNOWN_ROLE", message = unknownRole.Message });
                context.ExceptionHandled = true;
                break;
        }
    }
}
