using CMSAPI.Application.Models;

namespace CMSAPI.Application.Interfaces;

/// <summary>
/// Read-only access to the WhatsApp bot's LLM call log (dbo.llm_call_log, in the bot's own database, the same one
/// IWhatsAppBotStore reads). Throws WhatsAppBotUnavailableException when that database cannot be read.
/// </summary>
public interface IBotCallLogStore
{
    /// <summary>The newest calls of the last `hours` hours, at most `maxRows`; Truncated says there were more.</summary>
    Task<BotCallLogRead> RecentAsync(int hours, int maxRows);
}

/// <summary>Bot health for the CMS: how the bot's LLM calls are doing (volume, speed, fallbacks, errors).</summary>
public interface IBotObservabilityService
{
    /// <summary>One of BotObservabilityService.Windows; anything else throws ArgumentOutOfRangeException.</summary>
    Task<BotObsSummary> SummaryAsync(int hours);
}
