using Cove.Core.Auth;
using Cove.Data.Auth;
using Microsoft.AspNetCore.Mvc;

namespace Cove.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public class RolesController : ControllerBase
{
    private readonly IRoleService _roles;
    private readonly IPermissionRegistry _registry;
    private readonly ICurrentPrincipalAccessor _principalAccessor;
    private readonly RoleGrantGuard _guard;
    private readonly IAuditService _audit;

    public RolesController(
        IRoleService roles,
        IPermissionRegistry registry,
        ICurrentPrincipalAccessor principalAccessor,
        RoleGrantGuard guard,
        IAuditService audit)
    {
        _guard = guard;
        _audit = audit;
        _roles = roles;
        _registry = registry;
        _principalAccessor = principalAccessor;
    }

    [HttpGet]
    [RequiresPermission(Permissions.RolesRead)]
    public async Task<IActionResult> List(CancellationToken ct) =>
        Ok(await _roles.ListAsync(ct));

    [HttpGet("{id:int}")]
    [RequiresPermission(Permissions.RolesRead)]
    public async Task<IActionResult> Get(int id, CancellationToken ct)
    {
        var r = await _roles.GetAsync(id, ct);
        return r is null ? NotFound() : Ok(r);
    }

    [HttpGet("permissions")]
    [RequiresPermission(Permissions.RolesRead)]
    public IActionResult ListPermissions() =>
        Ok(_registry.All.OrderBy(p => p.Category).ThenBy(p => p.Key));

    [HttpPost]
    [RequiresPermission(Permissions.RolesWrite)]
    public async Task<IActionResult> Create([FromBody] CreateRoleRequest req, CancellationToken ct)
    {
        await DenyIfMissingAsync(_guard.Missing(req.Permissions, _principalAccessor.Current), ct);
        return Ok(await _roles.CreateAsync(req, _principalAccessor.Current, ct));
    }

    [HttpPut("{id:int}")]
    [RequiresPermission(Permissions.RolesWrite)]
    public async Task<IActionResult> Update(int id, [FromBody] UpdateRoleRequest req, CancellationToken ct)
    {
        if (req.Permissions is { } permissions)
            await DenyIfMissingAsync(
                await _guard.MissingForRoleChangeAsync(id, permissions, _principalAccessor.Current, ct), ct);
        return Ok(await _roles.UpdateAsync(id, req, _principalAccessor.Current, ct));
    }

    [HttpDelete("{id:int}")]
    [RequiresPermission(Permissions.RolesDelete)]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        await DenyIfMissingAsync(await _guard.MissingForRoleChangeAsync(id, [], _principalAccessor.Current, ct), ct);
        await _roles.DeleteAsync(id, _principalAccessor.Current, ct);
        return NoContent();
    }

    private Task DenyIfMissingAsync(IReadOnlyList<string> missing, CancellationToken ct)
        => this.DenyIfMissingAsync(
            _audit, _principalAccessor.Current, "You can only create, change or delete roles whose permissions you have.", missing, ct);
}
