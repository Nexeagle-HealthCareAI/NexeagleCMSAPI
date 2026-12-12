using System.Security.Claims;
using Asp.Versioning;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using CMSAPI.Authorization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CMSAPI.Controllers;

// The CMS side of connecting Claude, for the signed-in person:
//   GET    connect/claude/preview   what the Connect page shows (from the person's own permissions)
//   POST   connect/claude/allow     the person pressed Allow: returns where to send the browser
//   GET    connect/apps             My profile → Connected apps
//   DELETE connect/apps/{id}        disconnect one (yours; or anyone's with user-management.manage)
//   GET    connect/apps/all         every live connection (user-management.view)
[Authorize]
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/connect")]
public class ClaudeConnectController : ControllerBase
{
    private readonly IClaudeConnectService _connect;

    public ClaudeConnectController(IClaudeConnectService connect) => _connect = connect;

    private Guid? Me => Guid.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id) ? id : null;

    private bool Has(string permission) =>
        User.Claims.Any(c => c.Type == PermissionConstants.ClaimType && c.Value == permission);

    private IActionResult Reply<T>(WorkResult<T> r) =>
        r.Ok ? Ok(new { success = true, data = r.Data, message = r.Message }) : StatusCode(r.Status, new { success = false, message = r.Message });

    [HttpGet("claude/preview")]
    public async Task<IActionResult> Preview([FromQuery] string clientId, [FromQuery] string redirectUri)
    {
        if (Me is not Guid me) return Unauthorized(new { success = false, message = "Sign in again." });
        return Reply(await _connect.PreviewAsync(me, clientId, redirectUri));
    }

    [HttpPost("claude/allow")]
    public async Task<IActionResult> Allow([FromBody] ConnectAllowRequest request)
    {
        if (Me is not Guid me) return Unauthorized(new { success = false, message = "Sign in again." });
        return Reply(await _connect.AllowAsync(me, request));
    }

    [HttpGet("apps")]
    public async Task<IActionResult> Mine()
    {
        if (Me is not Guid me) return Unauthorized(new { success = false, message = "Sign in again." });
        return Ok(new { success = true, data = await _connect.GetMineAsync(me) });
    }

    [HttpGet("apps/all")]
    [HasPermission("user-management.view")]
    public async Task<IActionResult> All() => Ok(new { success = true, data = await _connect.GetAllAsync() });

    [HttpDelete("apps/{id:guid}")]
    public async Task<IActionResult> Disconnect(Guid id)
    {
        if (Me is not Guid me) return Unauthorized(new { success = false, message = "Sign in again." });
        return Reply(await _connect.DisconnectAsync(id, me, Has("user-management.manage")));
    }
}
