using System.Security.Claims;
using Asp.Versioning;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using CMSAPI.Authorization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CMSAPI.Controllers;

// CMS → Marketing → Business profile: the facts for NexEagle and Doctor Dekho, written once and pushed to the
// WhatsApp business profile, Google Business Profile and Facebook pages. Every route needs profiles.view; editing
// needs profiles.edit, and updating a channel also that channel's setting permission (checked in the service).
// Tables: 44_CMSDatabase_Business_Profiles.sql.
[Authorize]
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/profiles")]
[HasPermission("profiles.view")]
public class ProfilesController : ControllerBase
{
    private readonly IBrandProfileService _profiles;

    public ProfilesController(IBrandProfileService profiles) => _profiles = profiles;

    private bool Has(string permission) => User.HasClaim(PermissionConstants.ClaimType, permission);

    private ProfileActor Actor => new()
    {
        UserId = Guid.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id) ? id : null,
        Name = User.FindFirst("name")?.Value ?? User.FindFirst(ClaimTypes.Email)?.Value ?? "Someone",
        CanEdit = Has("profiles.edit"),
        CanWhatsApp = Has("whatsapp.settings"),
        CanGoogle = Has("google.connect"),
        CanSocial = Has("social.connect"),
    };

    private IActionResult Reply<T>(WorkResult<T> result) => result.Ok
        ? Ok(new { success = true, data = result.Data, message = result.Message })
        : StatusCode(result.Status, new { success = false, message = result.Message });

    [HttpGet]
    public async Task<IActionResult> Overview() => Reply(await _profiles.OverviewAsync(Actor));

    [HttpPut("{brand}")]
    public async Task<IActionResult> Save(string brand, [FromBody] BrandProfileSave request) => Reply(await _profiles.SaveAsync(Actor, brand, request));

    [HttpPut("channels/{channel}/{channelRef}/brand")]
    public async Task<IActionResult> Link(string channel, string channelRef, [FromBody] ProfileBrandRequest request) =>
        Reply(await _profiles.LinkAsync(Actor, channel, channelRef, request.Brand));

    [HttpGet("channels/{channel}/{channelRef}/preview")]
    public async Task<IActionResult> Preview(string channel, string channelRef) => Reply(await _profiles.PreviewAsync(Actor, channel, channelRef));

    [HttpPost("channels/{channel}/{channelRef}/apply")]
    public async Task<IActionResult> Apply(string channel, string channelRef) => Reply(await _profiles.ApplyAsync(Actor, channel, channelRef));

    [HttpGet("google/{accountId:guid}/locations")]
    public async Task<IActionResult> GoogleLocations(Guid accountId) => Reply(await _profiles.GoogleLocationsAsync(Actor, accountId));

    [HttpPut("google/{accountId:guid}/location")]
    public async Task<IActionResult> ChooseGoogleLocation(Guid accountId, [FromBody] GbpChooseRequest request) =>
        Reply(await _profiles.ChooseGoogleLocationAsync(Actor, accountId, request));
}
