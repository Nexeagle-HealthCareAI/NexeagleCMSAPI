using CMSAPI.Application.Models;

namespace CMSAPI.Application.Interfaces;

/// <summary>Marketing → Content Planner (script 58). Rules in ContentPlannerRules.</summary>
public interface IContentPlannerService
{
    /// <summary>The week (Monday to Sunday, India time) that holds this day, with every platform's pieces and empty slots.</summary>
    Task<PlannerWeekDto> WeekAsync(DateOnly day, string? voice, string? pillar, CancellationToken ct = default);
    Task<WorkResult<PlannerWeekDto>> SaveWeekAsync(ContentActor actor, DateOnly weekStart, PlannerWeekSave save, CancellationToken ct = default);

    Task<WorkResult<PlannerPieceDto>> PieceAsync(Guid contentId, CancellationToken ct = default);
    Task<WorkResult<PlannerPieceDto>> SavePieceAsync(ContentActor actor, Guid? contentId, PlannerPieceSave save, CancellationToken ct = default);
    /// <summary>A person posted it by hand: keep the post's link and mark that platform posted.</summary>
    Task<WorkResult<PlannerPieceDto>> MarkPostedAsync(ContentActor actor, Guid channelId, string url, CancellationToken ct = default);

    Task<PlannerMixDto> MixAsync(int year, int month, CancellationToken ct = default);

    Task<List<PlannerSeriesDto>> SeriesAsync(CancellationToken ct = default);
    Task<WorkResult<PlannerSeriesDto>> SaveSeriesAsync(ContentActor actor, Guid? seriesId, PlannerSeriesSave save, CancellationToken ct = default);

    Task<List<PlannerSlotDtoFull>> SlotsAsync(CancellationToken ct = default);
    Task<WorkResult<PlannerSlotDtoFull>> SaveSlotAsync(ContentActor actor, Guid? slotId, PlannerSlotSave save, CancellationToken ct = default);
}
