using CMSAPI.Application.Interfaces;

namespace CMSAPI.Services;

/// <summary>
/// CMS → Google in the background: every 10 minutes, sends Google Ads the Google leads that reached a chosen CRM
/// stage (Google → Setup → "Tell Google which leads turned into business"). Nothing is sent until that is set up.
/// Every 30 minutes reads Business Profile reviews (and answers the praise the rules allow when that switch is on);
/// once a day after 07:00 India time checks the day's share of pages with Search Console URL Inspection.
/// </summary>
public class GoogleWorker : BackgroundService
{
    private readonly IServiceProvider _services;
    private readonly ILogger<GoogleWorker> _logger;
    private DateTime _reviewsAt = DateTime.MinValue;
    private DateOnly _indexedOn;

    public GoogleWorker(IServiceProvider services, ILogger<GoogleWorker> logger)
    {
        _services = services;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken); } catch (OperationCanceledException) { return; }
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _services.CreateScope();
                var sent = await scope.ServiceProvider.GetRequiredService<IGoogleOutcomesService>().SendDueAsync(stoppingToken);
                if (sent > 0) _logger.LogInformation("Google: {Count} CRM results sent to Google Ads.", sent);

                if (DateTime.UtcNow - _reviewsAt >= TimeSpan.FromMinutes(30))
                {
                    _reviewsAt = DateTime.UtcNow;
                    var read = await scope.ServiceProvider.GetRequiredService<IGoogleReviewsService>().SyncAsync(stoppingToken);
                    if (read > 0) _logger.LogInformation("Google: {Count} reviews read.", read);
                }

                var india = DateTime.UtcNow.AddHours(5.5);
                if (india.Hour >= 7 && _indexedOn != DateOnly.FromDateTime(india))
                {
                    _indexedOn = DateOnly.FromDateTime(india);
                    var pages = await scope.ServiceProvider.GetRequiredService<IGoogleIndexService>().RunAsync(stoppingToken);
                    _logger.LogInformation("Google: {Count} pages checked in Search Console.", pages);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception ex) { _logger.LogError(ex, "Google worker failed; trying again in 10 minutes."); }
            try { await Task.Delay(TimeSpan.FromMinutes(10), stoppingToken); } catch (OperationCanceledException) { return; }
        }
    }
}
