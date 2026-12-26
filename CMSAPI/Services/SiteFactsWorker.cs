using CMSAPI.Application.Interfaces;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CMSAPI.Services;

/// <summary>Manage Website → Facts in the background: every 6 hours reads the pages and listings not read in a week.</summary>
public class SiteFactsWorker : BackgroundService
{
    private readonly IServiceProvider _services;
    private readonly ILogger<SiteFactsWorker> _logger;

    public SiteFactsWorker(IServiceProvider services, ILogger<SiteFactsWorker> logger)
    {
        _services = services;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(TimeSpan.FromMinutes(10), stoppingToken); } catch (TaskCanceledException) { return; }
        while (!stoppingToken.IsCancellationRequested)
        {
            foreach (var site in new[] { "doctordekho", "nexeagle" })
            {
                try
                {
                    using var scope = _services.CreateScope();
                    await scope.ServiceProvider.GetRequiredService<IFactsService>().CheckAsync(site, onlyDue: true, stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(ex, "Facts: reading {Site}'s pages and listings failed; trying again later.", site);
                }
            }
            try { await Task.Delay(TimeSpan.FromHours(6), stoppingToken); } catch (TaskCanceledException) { return; }
        }
    }
}
