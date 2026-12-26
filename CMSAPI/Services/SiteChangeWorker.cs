using CMSAPI.Application.Interfaces;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CMSAPI.Services;

/// <summary>
/// Manage Website → Log in the background: every 15 minutes tells IndexNow about pages whose CMS text changed, and reads
/// the Search Console figures for changes two weeks old, to say whether each one made its page do better or worse.
/// </summary>
public class SiteChangeWorker : BackgroundService
{
    private readonly IServiceProvider _services;
    private readonly ILogger<SiteChangeWorker> _logger;

    public SiteChangeWorker(IServiceProvider services, ILogger<SiteChangeWorker> logger)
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
                await scope.ServiceProvider.GetRequiredService<IChangeLog>().WorkAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Change log: IndexNow or the measure failed; trying again later.");
            }
            try { await Task.Delay(TimeSpan.FromMinutes(15), stoppingToken); } catch (TaskCanceledException) { return; }
        }
    }
}
