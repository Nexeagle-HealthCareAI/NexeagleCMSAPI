using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using CMSAPI.Data;
using Microsoft.EntityFrameworkCore;

using CMSAPI.Application.Services;
using CMSAPI.Application.Interfaces;

namespace CMSAPI.Services;

public class DripCampaignWorker : BackgroundService
{
    private readonly IServiceProvider _serviceProvider;
    private readonly ILogger<DripCampaignWorker> _logger;

    public DripCampaignWorker(IServiceProvider serviceProvider, ILogger<DripCampaignWorker> logger)
    {
        _serviceProvider = serviceProvider;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("Drip Campaign Worker started.");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ProcessDripCampaignsAsync(stoppingToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error processing drip campaigns");
            }

            // Run once a day or every hour, for demo purposes we run it frequently
            await Task.Delay(TimeSpan.FromHours(1), stoppingToken);
        }
    }

    private async Task ProcessDripCampaignsAsync(CancellationToken ct)
    {
        using var scope = _serviceProvider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CmsDbContext>();
        var waService = scope.ServiceProvider.GetRequiredService<IWhatsAppService>();

        // Find leads in "NEW" or "CONTACTED" state created within last 14 days
        var fourteenDaysAgo = DateTime.UtcNow.AddDays(-14);
        var leads = await db.CmsSalesLeads
            .Include(l => l.FollowUps)
            .Where(l => !l.IsDeleted
                     && !l.IsDndEnabled
                     && (l.Stage == LeadStages.Enquiry || l.Stage == LeadStages.Talking)
                     && l.CreatedAt >= fourteenDaysAgo)
            .ToListAsync(ct);

        foreach (var lead in leads)
        {
            // Halt drip sequence if the lead has responded
            bool hasInboundActivity = lead.FollowUps.Any(a => a.Direction == "INBOUND");
            if (hasInboundActivity)
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(lead.Mobile))
            {
                _logger.LogDebug("Skipping lead {LeadId}: no mobile number.", lead.LeadId);
                continue;
            }

            var daysSinceCreation = (DateTime.UtcNow - lead.CreatedAt).Days;

            // 14-day Drip schedule
            string? templateToRun = daysSinceCreation switch
            {
                1 => "day1_intro_pitch",
                3 => "day3_roi_case_study",
                7 => "day7_offline_mode_demo",
                14 => "day14_final_offer",
                _ => null
            };

            if (templateToRun != null)
            {
                // check if already sent this template
                var alreadySent = lead.FollowUps
                    .Any(a => a.TemplateName == templateToRun);

                if (!alreadySent)
                {
                    _logger.LogInformation("Sending {Template} to Lead {LeadId}", templateToRun, lead.LeadId);
                    var success = await waService.SendTemplateMessageAsync(lead.Mobile!, templateToRun, ct: ct);
                    if (success)
                    {
                        db.CmsSalesLeadFollowUps.Add(new Domain.Entities.CmsSalesLeadFollowUp
                        {
                            FollowUpId   = Guid.NewGuid(),
                            LeadId       = lead.LeadId,
                            ActivityType = "WHATSAPP_DRIP",
                            Direction    = "OUTBOUND",
                            TemplateName = templateToRun,
                            Notes        = $"Drip Campaign: {templateToRun}",
                            Status       = "SENT",
                            CreatedAt    = DateTime.UtcNow
                        });
                    }
                    else
                    {
                        _logger.LogWarning("WhatsApp send failed for lead {LeadId}, template {Template}.", lead.LeadId, templateToRun);
                    }
                }
            }
        }
        
        await db.SaveChangesAsync(ct);
    }
}
