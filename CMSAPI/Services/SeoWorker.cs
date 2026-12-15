using CMSAPI.Application.Interfaces;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CMSAPI.Services;

/// <summary>
/// The SEO monitor in the background (ISeoMonitorService):
///   * every 10 minutes: each site's home page answers (uptime);
///   * every night after 01:00 India time: reads up to Seo:PagesPerNight sitemap pages per site (default 400), oldest first,
///     for errors, structured data, links and near-copies; PageSpeed Insights for the busiest pages (weekly each); and then
///     tells Bing (IndexNow) which pages are new or changed (live sites only; Seo:IndexNow=false turns it off);
///   * Mondays after 08:00 India time: the weekly report per site.
/// Seo:Enabled=false turns it off.
/// </summary>
public class SeoWorker : BackgroundService
{
    private readonly IServiceProvider _services;
    private readonly IConfiguration _config;
    private readonly ILogger<SeoWorker> _logger;
    private DateOnly _pagesOn;

    public SeoWorker(IServiceProvider services, IConfiguration config, ILogger<SeoWorker> logger)
    {
        _services = services;
        _config = config;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (string.Equals(_config["Seo:Enabled"], "false", StringComparison.OrdinalIgnoreCase)) return;
        try { await Task.Delay(TimeSpan.FromMinutes(3), stoppingToken); } catch (TaskCanceledException) { return; }
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _services.CreateScope();
                var seo = scope.ServiceProvider.GetRequiredService<ISeoMonitorService>();
                await seo.CheckUptimeAsync(stoppingToken);

                var india = DateTime.UtcNow.AddHours(5.5);
                var today = DateOnly.FromDateTime(india);
                if (india.Hour >= 1 && _pagesOn != today)
                {
                    _pagesOn = today;
                    var max = int.TryParse(_config["Seo:PagesPerNight"], out var m) ? m : 400;
                    foreach (var site in new[] { "doctordekho", "nexeagle" })
                    {
                        var read = await seo.ReadPagesAsync(site, max, stoppingToken);
                        var vitals = await seo.ReadVitalsAsync(site, 5, stoppingToken);
                        var sent = await seo.SendIndexNowAsync(null, site, stoppingToken);
                        _logger.LogInformation("SEO monitor: {Site} {Pages} pages and {Vitals} speed checks read; IndexNow: {IndexNow}.", site, read, vitals, sent.Data?.Plain);
                        await scope.ServiceProvider.GetRequiredService<ISeoProgressService>().SnapshotAsync(site, stoppingToken);   // Progress: the day's health
                    }
                }
                var made = await seo.WeeklyReportsAsync(stoppingToken);
                if (made > 0) _logger.LogInformation("SEO monitor: {Count} weekly report(s) made.", made);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "SEO monitor run failed; trying again later.");
            }
            try { await Task.Delay(TimeSpan.FromMinutes(10), stoppingToken); } catch (TaskCanceledException) { return; }
        }
    }
}
