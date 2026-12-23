using CMSAPI.Application.Interfaces;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CMSAPI.Services;

/// <summary>
/// Content Planner in the background: every 10 minutes marks Facebook and Instagram platforms scheduled or posted as
/// their Social → Compose drafts move, with the post's link. Social posts them; nothing is posted here.
/// </summary>
public class ContentComposeSyncWorker : BackgroundService
{
    private readonly IServiceProvider _services;
    private readonly ILogger<ContentComposeSyncWorker> _logger;

    public ContentComposeSyncWorker(IServiceProvider services, ILogger<ContentComposeSyncWorker> logger)
    {
        _services = services;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(TimeSpan.FromMinutes(3), stoppingToken); } catch (TaskCanceledException) { return; }
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _services.CreateScope();
                var changed = await scope.ServiceProvider.GetRequiredService<IContentOpsService>().SyncComposeAsync(stoppingToken);
                if (changed > 0) _logger.LogInformation("Content Planner: {Count} platforms brought up to date from Compose.", changed);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Content Planner Compose sync failed; trying again later.");
            }
            try { await Task.Delay(TimeSpan.FromMinutes(10), stoppingToken); } catch (TaskCanceledException) { return; }
        }
    }
}
