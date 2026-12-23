using System.Security.Claims;
using System.Text.Json;
using Asp.Versioning;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using CMSAPI.Authorization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CMSAPI.Controllers;

// CMS → Manage Website → Site content, for nexeagle.com (script 57).
//   GET  website/content?site=nexeagle         every section: draft, published, changed
//   PUT  website/content/{key}                 save a draft (website.edit)
//   POST website/content/{key}/discard         drop the draft (website.edit)
//   POST website/content/publish               put drafts live (website.publish)
// The site reads GET website/public/nexeagle/content (published only), cached for five minutes.
[Authorize]
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/website/content")]
[HasPermission("website.view")]
public class SiteContentController : ControllerBase
{
    private readonly ISiteContentService _content;

    public SiteContentController(ISiteContentService content) => _content = content;

    private bool Has(string permission) => User.HasClaim(PermissionConstants.ClaimType, permission);

    private WebsiteActor Actor => new()
    {
        UserId = Guid.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id) ? id : Guid.Empty,
        Name = User.FindFirst("name")?.Value ?? User.FindFirst(ClaimTypes.Email)?.Value ?? "Someone",
        CanEdit = Has("website.edit"),
        CanPublish = Has("website.publish"),
    };

    private IActionResult Reply<T>(WorkResult<T> result) => result.Ok
        ? Ok(new { success = true, data = result.Data, message = result.Message })
        : StatusCode(result.Status, new { success = false, message = result.Message });

    [HttpGet]
    public async Task<IActionResult> Get([FromQuery] string? site, CancellationToken ct) => Reply(await _content.GetAsync(site, ct));

    [HttpPut("{key}")]
    [RequestSizeLimit(256 * 1024)]
    public async Task<IActionResult> Save(string key, [FromQuery] string? site, [FromBody] JsonElement value, CancellationToken ct) =>
        Reply(await _content.SaveDraftAsync(Actor, site, key, value, ct));

    [HttpPost("{key}/discard")]
    public async Task<IActionResult> Discard(string key, [FromQuery] string? site, CancellationToken ct) => Reply(await _content.DiscardAsync(Actor, site, key, ct));

    [HttpPost("publish")]
    public async Task<IActionResult> Publish([FromQuery] string? site, [FromBody] SiteContentPublish? body, CancellationToken ct) =>
        Reply(await _content.PublishAsync(Actor, site, body?.Keys, ct));
}

/// <summary>What nexeagle.com reads, with no sign-in: published sections only.</summary>
[AllowAnonymous]
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/website/public/nexeagle/content")]
public class SiteContentPublicController : ControllerBase
{
    private readonly ISiteContentService _content;

    public SiteContentPublicController(ISiteContentService content) => _content = content;

    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken ct)
    {
        Response.Headers["Cache-Control"] = "public, max-age=120";
        return Ok(new { success = true, data = await _content.PublishedAsync("nexeagle", ct) });
    }
}
