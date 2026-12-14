using Asp.Versioning;
using CMSAPI.Application.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CMSAPI.Controllers;

// What Doctor Dekho reads from Manage Website, with no sign-in: the places it serves and the page text that has been
// applied (never drafts). Both are public on the site anyway. Cached for five minutes.
//   GET website/public/{site}/places
//   GET website/public/{site}/page-texts
//   POST website/public/doctordekho/badge-seen   the site's badge was shown on another site (only for doctors already listed)
//   GET website/public/{site}/review-link         the brand's Google "write a review" link (Business profile), or null
//   GET website/public/doctordekho/condition-names Hindi and Hinglish names of condition pages added in the CMS
//   GET website/public/{site}/indexnow-key          the site's IndexNow key as plain text (the site serves it at /indexnow-key.txt)
[AllowAnonymous]
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/website/public")]
public class WebsitePublicController : ControllerBase
{
    private readonly IWebsiteService _website;
    private readonly IDoctorPresenceService _doctors;

    public WebsitePublicController(IWebsiteService website, IDoctorPresenceService doctors)
    {
        _website = website;
        _doctors = doctors;
    }

    [HttpPost("doctordekho/badge-seen")]
    public async Task<IActionResult> BadgeSeen([FromBody] CMSAPI.Application.Models.BadgeSeenRequest request) =>
        await _doctors.BadgeSeenAsync(request.Slug ?? string.Empty, request.Page ?? string.Empty) ? NoContent() : BadRequest();

    [HttpGet("{site}/places")]
    [ResponseCache(Duration = 300, Location = ResponseCacheLocation.Any)]
    public async Task<IActionResult> Places(string site, CancellationToken ct) =>
        Ok(new { success = true, data = await _website.PublicPlacesAsync(site, ct) });

    [HttpGet("{site}/review-link")]
    [ResponseCache(Duration = 600, Location = ResponseCacheLocation.Any)]
    public async Task<IActionResult> ReviewLink(string site, CancellationToken ct) =>
        Ok(new { success = true, data = new { url = await _website.PublicReviewLinkAsync(site, ct) } });

    [HttpGet("doctordekho/condition-names")]
    [ResponseCache(Duration = 600, Location = ResponseCacheLocation.Any)]
    public async Task<IActionResult> ConditionNames([FromServices] ISeoMonitorService seo, CancellationToken ct) =>
        Ok(new { success = true, data = await seo.PublicConditionNamesAsync(ct) });

    [HttpGet("{site}/indexnow-key")]
    [ResponseCache(Duration = 600, Location = ResponseCacheLocation.Any)]
    public async Task<IActionResult> IndexNowKey([FromServices] ISeoMonitorService seo, string site, CancellationToken ct) =>
        await seo.IndexNowKeyAsync(site, ct) is { } key ? Content(key, "text/plain") : NotFound();

    [HttpGet("{site}/page-texts")]
    [ResponseCache(Duration = 300, Location = ResponseCacheLocation.Any)]
    public async Task<IActionResult> PageTexts(string site, CancellationToken ct) =>
        Ok(new { success = true, data = await _website.PublicPageTextsAsync(site, ct) });
}
