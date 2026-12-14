using Asp.Versioning;
using CMSAPI.Application.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CMSAPI.Controllers;

// What Doctor Dekho reads from Manage Website, with no sign-in: the places it serves and the page text that has been
// applied (never drafts). Both are public on the site anyway. Cached for five minutes.
//   GET website/public/{site}/places
//   GET website/public/{site}/page-texts
[AllowAnonymous]
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/website/public")]
public class WebsitePublicController : ControllerBase
{
    private readonly IWebsiteService _website;

    public WebsitePublicController(IWebsiteService website) => _website = website;

    [HttpGet("{site}/places")]
    [ResponseCache(Duration = 300, Location = ResponseCacheLocation.Any)]
    public async Task<IActionResult> Places(string site, CancellationToken ct) =>
        Ok(new { success = true, data = await _website.PublicPlacesAsync(site, ct) });

    [HttpGet("{site}/page-texts")]
    [ResponseCache(Duration = 300, Location = ResponseCacheLocation.Any)]
    public async Task<IActionResult> PageTexts(string site, CancellationToken ct) =>
        Ok(new { success = true, data = await _website.PublicPageTextsAsync(site, ct) });
}
