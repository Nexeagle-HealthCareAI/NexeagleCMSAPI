using Asp.Versioning;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using CMSAPI.Authorization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;

namespace CMSAPI.Controllers;

// Manage Website → Facts (script 67): the same facts on every page, listing and AI answer. website.view to see,
// website.edit to change facts and listings and to read everything again now.
[Authorize]
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/website/facts")]
[HasPermission("website.view")]
public class SiteFactsController : ControllerBase
{
    private readonly IFactsService _facts;

    public SiteFactsController(IFactsService facts) => _facts = facts;

    private WebsiteActor Actor => new()
    {
        Name = User.FindFirst("name")?.Value ?? User.FindFirst(ClaimTypes.Email)?.Value ?? "Someone",
        CanEdit = User.HasClaim(PermissionConstants.ClaimType, "website.edit"),
        CanPublish = User.HasClaim(PermissionConstants.ClaimType, "website.publish"),
    };

    private IActionResult Reply<T>(WorkResult<T> r) => r.Ok
        ? Ok(new { success = true, data = r.Data, message = r.Message })
        : StatusCode(r.Status, new { success = false, message = r.Message });

    [HttpGet]
    public async Task<IActionResult> Get([FromQuery] string? site, CancellationToken ct) =>
        Ok(new { success = true, data = await _facts.GetAsync(site ?? "doctordekho", ct), canEdit = Actor.CanEdit });

    [HttpPost("fact")]
    public async Task<IActionResult> SaveFact([FromBody] SiteFactSave b, CancellationToken ct) => Reply(await _facts.SaveFactAsync(Actor, b, ct));

    [HttpPost("source")]
    public async Task<IActionResult> SaveSource([FromBody] FactSourceSave b, CancellationToken ct) => Reply(await _facts.SaveSourceAsync(Actor, b, ct));

    [HttpPost("check")]
    public async Task<IActionResult> Check([FromQuery] string? site, CancellationToken ct)
    {
        if (!Actor.CanEdit) return StatusCode(403, new { success = false, message = "Reading everything again needs the website.edit permission." });
        return Reply(await _facts.CheckAsync(site ?? "doctordekho", onlyDue: false, ct));
    }
}
