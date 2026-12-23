using System.Security.Claims;
using Asp.Versioning;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using CMSAPI.Authorization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CMSAPI.Controllers;

// Marketing → 1,000-doctor drive (script 60): the counter, the links per platform and post, and the settings.
// keywords.view to read, keywords.edit to make links and change settings. Joins come from WhatsApp (JOIN) and the
// nexeagle.com form; nothing is sent from here.
[Authorize]
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/marketing/drive")]
[HasPermission("keywords.view")]
public class DriveController : ControllerBase
{
    private readonly IDriveService _drive;

    public DriveController(IDriveService drive) => _drive = drive;

    private DriveActor Actor => new()
    {
        UserId = Guid.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id) ? id : null,
        Name = User.FindFirst("name")?.Value ?? User.FindFirst(ClaimTypes.Email)?.Value ?? "Someone",
        CanEdit = User.HasClaim(PermissionConstants.ClaimType, "keywords.edit"),
    };

    private IActionResult Reply<T>(WorkResult<T> result) => result.Ok
        ? Ok(new { success = true, data = result.Data, message = result.Message })
        : StatusCode(result.Status, new { success = false, message = result.Message });

    [HttpGet]
    public async Task<IActionResult> Overview(CancellationToken ct) => Ok(new { success = true, data = await _drive.OverviewAsync(ct), canEdit = Actor.CanEdit });

    [HttpGet("links")]
    public async Task<IActionResult> Links(CancellationToken ct) => Ok(new { success = true, data = await _drive.LinksAsync(ct), canEdit = Actor.CanEdit });

    [HttpPost("links")]
    public async Task<IActionResult> CreateLink([FromBody] DriveLinkSave save, CancellationToken ct) => Reply(await _drive.CreateLinkAsync(Actor, save, ct));

    [HttpGet("settings")]
    public async Task<IActionResult> Settings(CancellationToken ct) => Ok(new { success = true, data = await _drive.SettingsAsync(ct), canEdit = Actor.CanEdit });

    [HttpPut("settings")]
    public async Task<IActionResult> SaveSettings([FromBody] DriveSettingsSave save, CancellationToken ct) => Reply(await _drive.SaveSettingsAsync(Actor, save, ct));
}
