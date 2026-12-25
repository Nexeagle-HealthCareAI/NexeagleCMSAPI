using CMSAPI.Application.Models;

namespace CMSAPI.Application.Interfaces;

/// <summary>
/// Marketing → Videos (script 62). keywords.view to see, keywords.edit to upload, plan and render, brand.approve to
/// approve a version. The writing out and the rendering happen in the video worker's own container.
/// </summary>
public interface IVideoService
{
    Task<VideoListDto> ListAsync(CancellationToken ct = default);
    Task<WorkResult<VideoDetailDto>> GetAsync(Guid videoId, CancellationToken ct = default);
    /// <summary>The spoken words with their times on the raw clip, between two seconds.</summary>
    Task<List<SpokenWord>> WordsAsync(Guid videoId, double from, double to, CancellationToken ct = default);
    Task<WorkResult<VideoUploadStart>> CreateAsync(VideoActor actor, VideoCreate create, CancellationToken ct = default);
    /// <summary>One part of the recording, in order from 0. Returns the next part wanted.</summary>
    Task<WorkResult<int>> PartAsync(VideoActor actor, Guid videoId, int index, Stream body, long length, CancellationToken ct = default);
    Task<WorkResult<VideoDetailDto>> FinishUploadAsync(VideoActor actor, Guid videoId, CancellationToken ct = default);
    Task<WorkResult<VideoDetailDto>> SaveMetaAsync(VideoActor actor, Guid videoId, VideoMetaSave save, CancellationToken ct = default);
    Task<WorkResult<VideoDetailDto>> SavePlanAsync(VideoActor actor, Guid videoId, VideoPlan plan, CancellationToken ct = default);
    Task<WorkResult<VideoDetailDto>> RenderAsync(VideoActor actor, Guid videoId, CancellationToken ct = default);
    Task<WorkResult<VideoDetailDto>> FeedbackAsync(VideoActor actor, Guid videoId, string text, int? version, CancellationToken ct = default);
    Task<WorkResult<VideoDetailDto>> SaveTextsAsync(VideoActor actor, Guid videoId, VideoTexts texts, CancellationToken ct = default);
    Task<WorkResult<VideoDetailDto>> ApproveAsync(VideoActor actor, Guid videoId, int version, CancellationToken ct = default);
    Task<WorkResult<VideoDetailDto>> RetryAsync(VideoActor actor, Guid videoId, CancellationToken ct = default);
    /// <summary>A rendered version or its poster, by its key; null when the key is not this video's.</summary>
    Task<(Stream Content, string Mime, string Name)?> OpenFileAsync(Guid videoId, string key, CancellationToken ct = default);
    Task<List<VideoAssetDto>> AssetsAsync(CancellationToken ct = default);
    Task<WorkResult<VideoAssetDto>> AddAssetAsync(VideoActor actor, string kind, string? brand, string name, Stream content, string mime, long size, CancellationToken ct = default);
}
