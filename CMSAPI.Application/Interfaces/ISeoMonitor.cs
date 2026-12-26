using CMSAPI.Application.Models;

namespace CMSAPI.Application.Interfaces;

/// <summary>
/// Marketing → Manage Website's SEO monitor (script 50): rank moves per town from Search Console, site health (pages read
/// daily, uptime, Core Web Vitals), AI search (crawlers, visits from AI assistants, answers checked), the weekly report,
/// Hindi and Hinglish condition names, and the monitor's tasks for the ranked to-do list on Today.
/// </summary>
public interface ISeoMonitorService
{
    Task<RanksDto> RanksAsync(string? site, CancellationToken ct = default);
    Task<SiteHealthDto> HealthAsync(string? site, CancellationToken ct = default);
    Task<AiSearchDto> AiAsync(string? site, CancellationToken ct = default);
    Task<WorkResult<AiCheckDto>> SaveAiCheckAsync(WebsiteActor actor, AiCheckSave save, bool viaClaude, CancellationToken ct = default);
    Task<List<SeoReportDto>> ReportsAsync(string? site, CancellationToken ct = default);
    Task<WorkResult<SeoReportDto>> MakeReportAsync(WebsiteActor actor, string? site, CancellationToken ct = default);
    Task<List<ConditionNameDto>> ConditionNamesAsync(CancellationToken ct = default);
    Task<WorkResult<ConditionNameDto>> SaveConditionNameAsync(WebsiteActor actor, string slug, ConditionNameSave save, CancellationToken ct = default);
    Task<List<PublicConditionNameDto>> PublicConditionNamesAsync(CancellationToken ct = default);
    /// <summary>The monitor's items for Today's ranked to-do list.</summary>
    Task<List<FixItemDto>> TasksAsync(string site, CancellationToken ct = default);
    /// <summary>The site's IndexNow key, made on first use; null for an unknown site. Public: the site serves it at /indexnow-key.txt.</summary>
    Task<string?> IndexNowKeyAsync(string site, CancellationToken ct = default);
    /// <summary>Sends the site's new and changed pages to IndexNow (Bing). With actor: a person pressed "Send now".</summary>
    Task<WorkResult<IndexNowDto>> SendIndexNowAsync(WebsiteActor? actor, string site, CancellationToken ct = default);
    /// <summary>Tells IndexNow (Bing) about these pages now, e.g. after their CMS text changed. Ok, or why not, in words.</summary>
    Task<(bool Ok, string Note)> PingIndexNowAsync(string site, IReadOnlyList<string> paths, CancellationToken ct = default);

    // Background (SeoWorker)
    Task<int> ReadPagesAsync(string site, int max, CancellationToken ct = default);
    Task CheckUptimeAsync(CancellationToken ct = default);
    Task<int> ReadVitalsAsync(string site, int max, CancellationToken ct = default);
    Task<int> WeeklyReportsAsync(CancellationToken ct = default);
}

/// <summary>Manage Website → Progress (script 54): whether the SEO work is paying off, week by week.</summary>
public interface ISeoProgressService
{
    Task<ProgressDto> ProgressAsync(string? site, string? town, CancellationToken ct = default);
    /// <summary>Saves today's health snapshot (India time); the SEO worker calls it each night after reading the pages.</summary>
    Task<CMSAPI.Domain.Entities.SeoProgressDay> SnapshotAsync(string site, CancellationToken ct = default);
}
