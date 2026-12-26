using CMSAPI.Application.Interfaces;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CMSAPI.Services;

/// <summary>
/// Manage Website → Deploys in the background: every 2 minutes follows the GitHub Actions runs of nexeagle.com and
/// Doctor Dekho, checks each site after a deploy, and rolls Prod back by itself when the check fails twice.
/// </summary>
public class SiteDeployWorker : BackgroundService
{
    private readonly IServiceProvider _services;
    private readonly ILogger<SiteDeployWorker> _logger;

    public SiteDeployWorker(IServiceProvider services, ILogger<SiteDeployWorker> logger)
    {
        _services = services;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken); } catch (TaskCanceledException) { return; }
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _services.CreateScope();
                await scope.ServiceProvider.GetRequiredService<IDeployService>().SyncAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Deploys: reading GitHub failed; trying again later.");
            }
            try { await Task.Delay(TimeSpan.FromMinutes(2), stoppingToken); } catch (TaskCanceledException) { return; }
        }
    }
}
