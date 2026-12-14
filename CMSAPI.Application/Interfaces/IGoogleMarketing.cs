using CMSAPI.Application.Models;

namespace CMSAPI.Application.Interfaces;

/// <summary>
/// Google Business Profile reviews (script 47). Read every 30 minutes for each brand's linked location. Praise of
/// enough stars can be answered by the CMS on its own when the switch is on (ReviewRules); everything else gets a
/// draft that a person with google.reviews checks and posts. Claude can save drafts, never post.
/// </summary>
public interface IGoogleReviewsService
{
    Task<WorkResult<GoogleReviewsDto>> ListAsync(GoogleActor actor, string? brand, string? view);
    Task<GoogleReviewCounts> CountsAsync();
    Task<WorkResult<GoogleReviewSettingsDto>> SaveSettingsAsync(GoogleActor actor, GoogleReviewSettingsDto settings);
    Task<WorkResult<GoogleReviewDto>> SaveDraftAsync(GoogleActor actor, Guid reviewId, string text);
    /// <summary>Posts the reply on Google (public).</summary>
    Task<WorkResult<GoogleReviewDto>> PostAsync(GoogleActor actor, Guid reviewId, string text);
    Task<WorkResult<GoogleReviewDto>> SkipAsync(GoogleActor actor, Guid reviewId);
    /// <summary>Reads new reviews and answers the ones the rules allow. Called by the worker.</summary>
    Task<int> SyncAsync(CancellationToken ct);
}

/// <summary>Search Console indexing (script 47): which important pages Google has, why not, and the sitemaps.</summary>
public interface IGoogleIndexService
{
    Task<WorkResult<GoogleIndexDto>> OverviewAsync(Guid accountId, string? view);
    Task<WorkResult<GoogleIndexItem>> InspectAsync(GoogleActor actor, Guid accountId, string url);
    Task<WorkResult<GoogleIndexDto>> SubmitSitemapAsync(GoogleActor actor, Guid accountId, string? url);
    /// <summary>Checks the day's share of pages. Called by the worker once a day.</summary>
    Task<int> RunAsync(CancellationToken ct);
}

/// <summary>Google Ads suggestions (read and suggest only; nothing is changed or spent from here).</summary>
public interface IGoogleAdsAdviceService
{
    Task<WorkResult<GoogleAdsAdviceDto>> AdviceAsync(Guid accountId, CancellationToken ct = default);
}
