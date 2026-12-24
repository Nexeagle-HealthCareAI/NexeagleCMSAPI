using CMSAPI.Application.Models;

namespace CMSAPI.Application.Interfaces;

/// <summary>
/// Content Planner publishing, results and consent (script 61): what is due today, Facebook and Instagram sent to
/// Social → Compose (which approves, schedules and posts), results per post, the consent register and the checks
/// before approval. keywords.view reads, keywords.edit changes. Nothing is posted from here.
/// </summary>
public interface IContentOpsService
{
    Task<ContentChecksDto> ChecksAsync(Guid contentId, CancellationToken ct = default);
    /// <summary>Posts due by the end of the given day (India time), and overdue ones, not posted or skipped.</summary>
    Task<List<ContentDueDto>> DueAsync(DateOnly day, CancellationToken ct = default);
    Task<WorkResult<PlannerPieceDto>> ToComposeAsync(ContentOpsActor actor, Guid channelId, CancellationToken ct = default);
    /// <summary>Brings Facebook and Instagram platforms up to date with their Compose drafts (scheduled, posted).</summary>
    Task<int> SyncComposeAsync(CancellationToken ct = default);
    Task<ContentResultsDto> ResultsAsync(int year, int month, CancellationToken ct = default);
    Task<WorkResult<ContentResultRow>> SaveResultsAsync(ContentOpsActor actor, Guid channelId, ContentResultSave save, CancellationToken ct = default);
    Task<List<ContentConsentDto>> ConsentsAsync(CancellationToken ct = default);
    Task<WorkResult<ContentConsentDto>> SaveConsentAsync(ContentOpsActor actor, Guid? consentId, ContentConsentSave save, CancellationToken ct = default);
}
