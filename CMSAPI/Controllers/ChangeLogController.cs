using Asp.Versioning;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using CMSAPI.Authorization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;

namespace CMSAPI.Controllers;

// Manage Website → Log (script 66): every change that went live on nexeagle.com or Doctor Dekho from the CMS, what it
// changed and, two weeks on, whether the page did better. website.view to see, website.publish to undo.
[Authorize]
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/website/changes")]
[HasPermission("website.view")]
public class ChangeLogController : ControllerBase
{
    private readonly IChangeLog _log;

    public ChangeLogController(IChangeLog log) => _log = log;

    private WebsiteActor Actor => new()
    {
        Name = User.FindFirst("name")?.Value ?? User.FindFirst(ClaimTypes.Email)?.Value ?? "Someone",
        CanEdit = User.HasClaim(PermissionConstants.ClaimType, "website.edit"),
        CanPublish = User.HasClaim(PermissionConstants.ClaimType, "website.publish"),
    };

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? site, [FromQuery] int? days, CancellationToken ct)
    {
        var r = await _log.ListAsync(site ?? "doctordekho", days ?? 60, ct);
        return Ok(new { success = true, data = r.Data, canUndo = Actor.CanPublish });
    }

    [HttpPost("{id:guid}/undo")]
    public async Task<IActionResult> Undo(Guid id, CancellationToken ct)
    {
        var r = await _log.UndoAsync(Actor, id, ct);
        return r.Ok ? Ok(new { success = true, data = r.Data, message = r.Message }) : StatusCode(r.Status, new { success = false, message = r.Message });
    }
}
