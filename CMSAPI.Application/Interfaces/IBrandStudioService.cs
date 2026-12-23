using CMSAPI.Application.Models;

namespace CMSAPI.Application.Interfaces;

/// <summary>
/// Marketing → Brand Studio: the Question Bank (from Keywords searches and enquiry counts), one answer per question,
/// and the answer written for each channel. brand.view reads; brand.write writes and sends for review; brand.approve
/// approves NexEagle and general answers and posts; brand.health approves Doctor Dekho health answers. Claude (through
/// the connector) writes drafts only.
/// </summary>
public interface IBrandStudioService
{
    Task<WorkResult<StudioListDto>> QuestionsAsync(StudioActor actor, string brand, string? status, string? search);
    Task<WorkResult<StudioDetailDto>> QuestionAsync(StudioActor actor, Guid questionId);
    Task<WorkResult<StudioQuestionDto>> AddAsync(StudioActor actor, StudioAddRequest request);
    /// <summary>Pillar, series, voice and week of a question or idea.</summary>
    Task<WorkResult<StudioDetailDto>> SavePlanAsync(StudioActor actor, Guid questionId, StudioPlanFields fields);
    /// <summary>Makes or updates its Content Planner piece (needs keywords.edit as well). Nothing is posted.</summary>
    Task<WorkResult<StudioDetailDto>> ToPlannerAsync(StudioActor actor, Guid questionId, IContentPlannerService planner);
    Task<WorkResult<StudioQuestionDto>> SkipAsync(StudioActor actor, Guid questionId, string? reason, bool skip);
    Task<WorkResult<StudioDetailDto>> SaveAnswerAsync(StudioActor actor, Guid questionId, StudioAnswerSave request);
    Task<WorkResult<StudioDetailDto>> ReviewAsync(StudioActor actor, Guid questionId, StudioReviewRequest request);
    Task<WorkResult<StudioDetailDto>> SavePieceAsync(StudioActor actor, Guid questionId, string channel, StudioPieceSave request);
    /// <summary>Facebook and Instagram go to Social → Compose as one draft; Google Business Profile is posted through Google.</summary>
    Task<WorkResult<StudioDetailDto>> SendAsync(StudioActor actor, Guid questionId, string channel);
    /// <summary>A channel posted by hand: the link to it. url null with skip true: not posting there.</summary>
    Task<WorkResult<StudioDetailDto>> MarkAsync(StudioActor actor, Guid questionId, string channel, string? url, bool skip);
    Task<WorkResult<List<StudioPostedItem>>> PostedAsync(string? brand, int take);
    /// <summary>Finds questions in the searches and counts the enquiries about each. Called by the worker.</summary>
    Task<int> RefreshAsync(CancellationToken ct);
}
