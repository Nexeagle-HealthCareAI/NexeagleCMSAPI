using Asp.Versioning;
using CMSAPI.Application.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace CMSAPI.Controllers;

/// <summary>Vita's AI answers on nexeagle.com, with no sign-in (the site's own /api/vita calls this). See VitaSiteChatService.</summary>
[AllowAnonymous]
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/website/public/nexeagle/vita")]
public class VitaSiteChatController : ControllerBase
{
    private readonly IVitaSiteChatService _vita;

    public VitaSiteChatController(IVitaSiteChatService vita) => _vita = vita;

    [HttpPost("ask")]
    [RequestSizeLimit(16 * 1024)]
    [EnableRateLimiting("vitasite")]
    public async Task<IActionResult> Ask([FromBody] VitaSiteAsk ask, CancellationToken ct)
    {
        var a = await _vita.AskAsync(ask ?? new VitaSiteAsk(), ct);
        if (!a.Ok) return StatusCode(503, new { success = false, message = "Vita can't answer that right now." });
        return Ok(new { success = true, data = a });
    }
}
