using CMSAPI.Application.Interfaces;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CMSAPI.Services;

/// <summary>
/// Marketing → Manage Website in the background, so the screens open at once and the team only reviews:
///   * every 6 hours: reads Doctor Dekho's and nexeagle.com's sitemaps and works out coverage and the fix list;
///   * once a day after 06:00 India time: saves CMS suggestions as drafts for the busiest page-two pages that have
///     no text yet (Website:DailySuggestions, default 5; 0 turns it off). Drafts are never put live by this;
///   * once a day: reads Doctor Dekho's doctors, their page gaps and the links to them (IDoctorPresenceService);
///   * once a day: removes job applications 12 months after their job closed, as nexeagle.com's privacy policy says (ICareersService).
/// </summary>
public class WebsiteWorker : BackgroundService
{
    private readonly IServiceProvider _services;
    private readonly IConfiguration _config;
    private readonly ILogger<WebsiteWorker> _logger;
    private DateOnly _suggestedOn;
    private DateOnly _doctorsOn;
    private DateOnly _purgedOn;

    public WebsiteWorker(IServiceProvider services, IConfiguration config, ILogger<WebsiteWorker> logger)
    {
        _services = services;
        _config = config;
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
                var website = scope.ServiceProvider.GetRequiredService<IWebsiteService>();
                foreach (var site in new[] { "doctordekho", "nexeagle" }) await website.WarmAsync(site, stoppingToken);
                if (_doctorsOn != DateOnly.FromDateTime(DateTime.UtcNow.AddHours(5.5)))
                {
                    var read = await scope.ServiceProvider.GetRequiredService<IDoctorPresenceService>().RefreshAsync(stoppingToken);
                    if (read > 0) _doctorsOn = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(5.5));
                    _logger.LogInformation("Manage Website: {Count} Doctor Dekho doctors read.", read);
                }

                var india = DateTime.UtcNow.AddHours(5.5);
                var today = DateOnly.FromDateTime(india);
                if (_purgedOn != today)
                {
                    var removed = await scope.ServiceProvider.GetRequiredService<ICareersService>().PurgeAsync(stoppingToken);
                    _purgedOn = today;
                    if (removed > 0) _logger.LogInformation("Careers: {Count} applications past their 12 months removed.", removed);
                }
                var max = int.TryParse(_config["Website:DailySuggestions"], out var m) ? m : 5;
                if (india.Hour >= 6 && _suggestedOn != today && max > 0)
                {
                    var made = await website.AutoSuggestAsync("doctordekho", max, stoppingToken);
                    _suggestedOn = today;
                    if (made > 0) await website.WarmAsync("doctordekho", stoppingToken);
                    _logger.LogInformation("Manage Website: {Count} page text suggestions saved as drafts.", made);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Manage Website background run failed; trying again later.");
            }
            try { await Task.Delay(TimeSpan.FromHours(6), stoppingToken); } catch (TaskCanceledException) { return; }
        }
    }
}
