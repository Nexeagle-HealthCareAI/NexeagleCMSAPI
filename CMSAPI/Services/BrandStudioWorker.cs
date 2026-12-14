using CMSAPI.Application.Interfaces;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CMSAPI.Services;

/// <summary>
/// Marketing → Brand Studio in the background: every 12 hours finds new questions in Keywords and counts how often the
/// enquiry inboxes asked each one, so the question bank is ready when the team opens it. Nothing is written or posted.
/// </summary>
public class BrandStudioWorker : BackgroundService
{
    private readonly IServiceProvider _services;
    private readonly ILogger<BrandStudioWorker> _logger;

    public BrandStudioWorker(IServiceProvider services, ILogger<BrandStudioWorker> logger)
    {
        _services = services;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(TimeSpan.FromMinutes(5), stoppingToken); } catch (TaskCanceledException) { return; }
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _services.CreateScope();
                var changed = await scope.ServiceProvider.GetRequiredService<IBrandStudioService>().RefreshAsync(stoppingToken);
                _logger.LogInformation("Brand Studio: {Count} questions added or updated.", changed);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Brand Studio question refresh failed; trying again later.");
            }
            try { await Task.Delay(TimeSpan.FromHours(12), stoppingToken); } catch (TaskCanceledException) { return; }
        }
    }
}
