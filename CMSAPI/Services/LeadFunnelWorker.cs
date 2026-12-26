using CMSAPI.Application.Interfaces;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CMSAPI.Services;

/// <summary>
/// The lead funnel in the background (script 68): every 5 minutes reads WhatsApp, Facebook, Instagram, lead forms, the
/// drive and logged calls into each lead's touches, guesses who is writing on new chats, keeps first and last touch, and
/// moves leads on where the CMS can see it (a reply, a link, the first patient, a verified listing, a payment), sorts
/// what leads ask, and sends results of Meta ad leads back to Meta when that is switched on.
/// </summary>
public class LeadFunnelWorker : BackgroundService
{
    private readonly IServiceProvider _services;
    private readonly ILogger<LeadFunnelWorker> _logger;

    public LeadFunnelWorker(IServiceProvider services, ILogger<LeadFunnelWorker> logger)
    {
        _services = services;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(TimeSpan.FromMinutes(2), stoppingToken); } catch (TaskCanceledException) { return; }
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _services.CreateScope();
                var r = await scope.ServiceProvider.GetRequiredService<ILeadFunnelService>().WorkAsync(stoppingToken);
                if (r.Touches + r.Moved + r.Linked > 0)
                    _logger.LogInformation("Lead funnel: {Touches} touches, {Suggested} chats guessed, {Moved} moved, {Linked} linked, {Quiet} gone quiet, {Asked} questions sorted.",
                        r.Touches, r.Suggested, r.Moved, r.Linked, r.GoneQuiet, r.Asked);
                // Results back to Meta (MARKETING-36), after the moves of this run; off until turned on in Leads → Channels.
                var m = await scope.ServiceProvider.GetRequiredService<IMetaOutcomes>().SendDueAsync(stoppingToken);
                if (m.Sent + m.Failed + m.Skipped > 0)
                    _logger.LogInformation("Meta results: {Sent} sent, {Failed} failed, {Skipped} too old.", m.Sent, m.Failed, m.Skipped);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Lead funnel: the background run failed; trying again in 5 minutes.");
            }
            try { await Task.Delay(TimeSpan.FromMinutes(5), stoppingToken); } catch (TaskCanceledException) { return; }
        }
    }
}
