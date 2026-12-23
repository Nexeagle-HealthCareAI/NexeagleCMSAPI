using Asp.Versioning;
using CMSAPI.Application.Interfaces;
using CMSAPI.Authorization;
using CMSAPI.Data.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CMSAPI.Controllers;

// Backs the CMS "Bot health" page: how the WhatsApp bot's LLM calls are doing. Read only, aggregates only
// (no message text, no phone numbers). Dev reads the bot's dev database and prod the bot's prod database.
[Authorize]
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/bot-observability")]
public class BotObservabilityController : ControllerBase
{
    private readonly IBotObservabilityService _service;

    public BotObservabilityController(IBotObservabilityService service)
    {
        _service = service;
    }

    // hours: 1, 6, 24, 72 or 168 (default 24).
    [HasPermission("bot-observability.view")]
    [HttpGet("summary")]
    public async Task<IActionResult> GetSummary([FromQuery] int hours = 24)
    {
        if (!BotObservabilityService.Windows.Contains(hours))
            return BadRequest(new { success = false, message = $"hours must be one of {string.Join(", ", BotObservabilityService.Windows)}." });
        try
        {
            return Ok(await _service.SummaryAsync(hours));
        }
        catch (WhatsAppBotUnavailableException ex)
        {
            return StatusCode(503, new { success = false, message = "The WhatsApp bot's call log cannot be read right now. " + ex.Message });
        }
    }
}
