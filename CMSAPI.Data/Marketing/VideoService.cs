using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using CMSAPI.Application.Services;
using CMSAPI.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using R = CMSAPI.Application.Models.ContentPlannerRules;

namespace CMSAPI.Data.Marketing;

/// <summary>
/// See IVideoService. Uploads go to the Docs object store in 4 MB parts (videos/source/…); the video worker joins them,
/// writes out the sound and renders each shape into social/media/videos/…, where Social → Compose can post it.
/// </summary>
public class VideoService : IVideoService
{
    private readonly CmsDbContext _db;
    private readonly IDocFileStore _files;
    private readonly Func<DateTime> _now;

    public VideoService(CmsDbContext db, IDocFileStore files) : this(db, files, () => DateTime.UtcNow) { }

    internal VideoService(CmsDbContext db, IDocFileStore files, Func<DateTime> now)
    {
        _db = db;
        _files = files;
        _now = now;
    }

    private static WorkResult<T> Fail<T>(int status, string message) => WorkResult<T>.Fail(status, message);
    private const string NeedEdit = "Videos need \"Sort keywords, make topics and plan content\" (keywords.edit).";

    // ───────────────────────────── Reading ─────────────────────────────

    public async Task<VideoListDto> ListAsync(CancellationToken ct = default)
    {
        var rows = await _db.Videos.AsNoTracking().OrderByDescending(v => v.UpdatedAt).Take(200).ToListAsync(ct);
        var pieceIds = rows.Where(r => r.ContentId != null).Select(r => r.ContentId!.Value).Distinct().ToList();
        var titles = pieceIds.Count == 0 ? new Dictionary<Guid, string>()
            : await _db.KeywordContent.AsNoTracking().Where(k => pieceIds.Contains(k.ContentId)).ToDictionaryAsync(k => k.ContentId, k => k.Title, ct);
        var beat = await _db.VideoWorkerBeats.AsNoTracking().FirstOrDefaultAsync(ct);
        return new VideoListDto
        {
            Videos = rows.Select(v =>
            {
                var versions = VideoRules.Versions(v.VersionsJson);
                var show = versions.Where(x => x.N == (v.ApprovedVersion ?? versions.Select(y => y.N).DefaultIfEmpty(0).Max())).OrderBy(x => x.Shape == "9x16" ? 0 : 1).FirstOrDefault();
                return new VideoListItem
                {
                    VideoId = v.VideoId, Title = v.Title, Brand = v.Brand, Lang = v.Lang, Status = v.Status, Seconds = v.Seconds,
                    ContentId = v.ContentId, PieceTitle = v.ContentId is { } c && titles.TryGetValue(c, out var t) ? t : null,
                    Versions = versions.Select(x => x.N).Distinct().Count(), ApprovedVersion = v.ApprovedVersion, PosterKey = show?.PosterKey,
                    Error = v.Error, CreatedByName = v.CreatedByName, CreatedAt = v.CreatedAt, UpdatedAt = v.UpdatedAt,
                };
            }).ToList(),
            WorkerSeenAt = beat?.SeenAt, WorkerInfo = beat?.Info,
            StorageReady = _files.IsConfigured, PartBytes = VideoRules.PartBytes, MaxBytes = VideoRules.MaxBytes,
        };
    }

    public async Task<WorkResult<VideoDetailDto>> GetAsync(Guid videoId, CancellationToken ct = default)
    {
        var v = await _db.Videos.AsNoTracking().FirstOrDefaultAsync(x => x.VideoId == videoId, ct);
        return v == null ? Fail<VideoDetailDto>(404, "That video is not here.") : WorkResult<VideoDetailDto>.Success(await DetailAsync(v, ct));
    }

    private async Task<VideoDetailDto> DetailAsync(Video v, CancellationToken ct)
    {
        var plan = VideoRules.Plan(v.PlanJson);
        var texts = VideoRules.Texts(v.TextsJson);
        var checks = await ChecksAsync(v, plan, texts, ct);
        string? piece = v.ContentId is { } c ? await _db.KeywordContent.AsNoTracking().Where(k => k.ContentId == c).Select(k => k.Title).FirstOrDefaultAsync(ct) : null;
        return new VideoDetailDto
        {
            VideoId = v.VideoId, Title = v.Title, Brand = v.Brand, Lang = v.Lang, People = v.People, Status = v.Status,
            SourceName = v.SourceName, SourceBytes = v.SourceBytes, Seconds = v.Seconds, Width = v.Width, Height = v.Height,
            ContentId = v.ContentId, PieceTitle = piece,
            Sentences = VideoRules.Sentences(v.TranscriptJson), Plan = plan, PlanVersion = v.PlanVersion,
            PlanSeconds = plan == null ? null : Math.Round(VideoRules.Length(plan), 1),
            Versions = VideoRules.Versions(v.VersionsJson).OrderByDescending(x => x.N).ThenBy(x => Array.IndexOf(VideoRules.AllShapes, x.Shape)).ToList(),
            Feedback = VideoRules.Feedback(v.FeedbackJson), Texts = texts,
            ApprovedVersion = v.ApprovedVersion, ApprovedByName = v.ApprovedByName, ApprovedAt = v.ApprovedAt,
            Must = checks.Must, Should = checks.Should,
            Error = v.Error, CreatedByName = v.CreatedByName, CreatedAt = v.CreatedAt, UpdatedAt = v.UpdatedAt,
        };
    }

    public async Task<List<SpokenWord>> WordsAsync(Guid videoId, double from, double to, CancellationToken ct = default)
    {
        var json = await _db.Videos.AsNoTracking().Where(x => x.VideoId == videoId).Select(x => x.TranscriptJson).FirstOrDefaultAsync(ct);
        return VideoRules.Words(json).Where(w => w.To >= from && w.From <= to).ToList();
    }

    /// <summary>The Content Playbook's checks on everything heard or read in the video, and on who is in it.</summary>
    private async Task<ContentGuardrails.Result> ChecksAsync(Video v, VideoPlan? plan, VideoTexts texts, CancellationToken ct)
    {
        var text = VideoRules.AllText(plan, v.TranscriptJson, texts) + "\n" + v.People;
        string? note = null;
        if (v.ContentId is { } c) note = await _db.KeywordContent.AsNoTracking().Where(k => k.ContentId == c).Select(k => k.RecordingNote).FirstOrDefaultAsync(ct);
        return ContentGuardrails.Check(text, await ContentOpsService.ConsentListAsync(_db, ct), R.IndiaDay(_now()), note, video: true);
    }

    // ───────────────────────────── Upload ─────────────────────────────

    public async Task<WorkResult<VideoUploadStart>> CreateAsync(VideoActor actor, VideoCreate c, CancellationToken ct = default)
    {
        if (!actor.CanEdit) return Fail<VideoUploadStart>(403, NeedEdit);
        if (actor.ViaClaude) return Fail<VideoUploadStart>(403, "Recordings are uploaded in the CMS (Marketing → Videos).");
        if (!_files.IsConfigured) return Fail<VideoUploadStart>(503, "File storage is not set up on this server.");
        var title = (c.Title ?? string.Empty).Trim();
        if (title.Length == 0) return Fail<VideoUploadStart>(400, "Give the video a title.");
        if (title.Length > 200) return Fail<VideoUploadStart>(400, "Keep the title under 200 letters.");
        if (!VideoRules.Brands.Contains(c.Brand)) return Fail<VideoUploadStart>(400, "Choose NexEagle or Doctor Dekho.");
        if (!VideoRules.Langs.Contains(c.Lang)) return Fail<VideoUploadStart>(400, "Choose Hindi, Hinglish or English.");
        var ext = Path.GetExtension(c.FileName ?? string.Empty).ToLowerInvariant();
        if (!VideoRules.VideoExt.Contains(ext)) return Fail<VideoUploadStart>(400, "Upload an MP4, MOV, M4V, 3GP, MKV or WEBM video.");
        if (c.Bytes <= 0) return Fail<VideoUploadStart>(400, "That file is empty.");
        if (c.Bytes > VideoRules.MaxBytes) return Fail<VideoUploadStart>(400, "Videos can be up to 1.5 GB. Export it again at 1080p from the phone.");
        if (c.ContentId is { } cid && !await _db.KeywordContent.AnyAsync(k => k.ContentId == cid, ct)) return Fail<VideoUploadStart>(400, "That Content Planner piece does not exist.");
        var now = _now();
        var name = Path.GetFileName(c.FileName!);
        var v = new Video
        {
            VideoId = Guid.NewGuid(), Title = title, Brand = c.Brand, Lang = c.Lang, People = Clip(c.People, 400), ContentId = c.ContentId,
            Status = "uploading", SourceName = name.Length > 200 ? name[^200..] : name, SourceBytes = c.Bytes,
            CreatedByUserId = actor.UserId, CreatedByName = actor.Name, CreatedAt = now, UpdatedAt = now,
        };
        _db.Videos.Add(v);
        await _db.SaveChangesAsync(ct);
        return WorkResult<VideoUploadStart>.Success(new VideoUploadStart { VideoId = v.VideoId, PartBytes = VideoRules.PartBytes, Parts = VideoRules.Parts(c.Bytes) });
    }

    public async Task<WorkResult<int>> PartAsync(VideoActor actor, Guid videoId, int index, Stream body, long length, CancellationToken ct = default)
    {
        if (!actor.CanEdit) return Fail<int>(403, NeedEdit);
        var v = await _db.Videos.FirstOrDefaultAsync(x => x.VideoId == videoId, ct);
        if (v == null) return Fail<int>(404, "That video is not here.");
        if (v.Status != "uploading") return Fail<int>(409, "This video is uploaded already.");
        var parts = VideoRules.Parts(v.SourceBytes);
        if (index < v.PartsIn) return WorkResult<int>.Success(v.PartsIn);
        if (index > v.PartsIn) return Fail<int>(409, $"Part {v.PartsIn + 1} is missing; carry on from there.");
        if (index >= parts) return Fail<int>(400, "More parts came than the file has.");
        var expect = index == parts - 1 ? v.SourceBytes - (long)index * VideoRules.PartBytes : VideoRules.PartBytes;
        var buffer = new MemoryStream((int)Math.Min(expect, VideoRules.PartBytes));
        await body.CopyToAsync(buffer, ct);
        if (buffer.Length != expect) return Fail<int>(400, $"Part {index + 1} should be {expect:N0} bytes but {buffer.Length:N0} came. Send it again.");
        buffer.Position = 0;
        try { await _files.SaveAsync(VideoRules.PartKey(v.VideoId, index), buffer, "application/octet-stream"); }
        catch (DocStorageException ex) { return Fail<int>(503, ex.Message); }
        v.PartsIn = index + 1;
        v.UpdatedAt = _now();
        await _db.SaveChangesAsync(ct);
        return WorkResult<int>.Success(v.PartsIn);
    }

    public async Task<WorkResult<VideoDetailDto>> FinishUploadAsync(VideoActor actor, Guid videoId, CancellationToken ct = default)
    {
        if (!actor.CanEdit) return Fail<VideoDetailDto>(403, NeedEdit);
        var v = await _db.Videos.FirstOrDefaultAsync(x => x.VideoId == videoId, ct);
        if (v == null) return Fail<VideoDetailDto>(404, "That video is not here.");
        if (v.Status != "uploading") return WorkResult<VideoDetailDto>.Success(await DetailAsync(v, ct));
        if (v.PartsIn < VideoRules.Parts(v.SourceBytes)) return Fail<VideoDetailDto>(409, $"Only {v.PartsIn} of {VideoRules.Parts(v.SourceBytes)} parts came. Carry on uploading.");
        v.Status = "uploaded";
        v.Error = null;
        v.UpdatedAt = _now();
        await _db.SaveChangesAsync(ct);
        return WorkResult<VideoDetailDto>.Success(await DetailAsync(v, ct), "Uploaded. The video worker writes out what is said next; it takes about a minute for every five minutes of video.");
    }

    // ───────────────────────────── Editing ─────────────────────────────

    public async Task<WorkResult<VideoDetailDto>> SaveMetaAsync(VideoActor actor, Guid videoId, VideoMetaSave s, CancellationToken ct = default)
    {
        if (!actor.CanEdit) return Fail<VideoDetailDto>(403, NeedEdit);
        var v = await _db.Videos.FirstOrDefaultAsync(x => x.VideoId == videoId, ct);
        if (v == null) return Fail<VideoDetailDto>(404, "That video is not here.");
        if (s.Title != null)
        {
            var t = s.Title.Trim();
            if (t.Length == 0 || t.Length > 200) return Fail<VideoDetailDto>(400, "Give the video a title under 200 letters.");
            v.Title = t;
        }
        if (s.Lang != null)
        {
            if (!VideoRules.Langs.Contains(s.Lang)) return Fail<VideoDetailDto>(400, "Choose Hindi, Hinglish or English.");
            v.Lang = s.Lang;
        }
        if (s.People != null) v.People = Clip(s.People, 400);
        if (s.ClearContent) v.ContentId = null;
        else if (s.ContentId is { } cid)
        {
            if (!await _db.KeywordContent.AnyAsync(k => k.ContentId == cid, ct)) return Fail<VideoDetailDto>(400, "That Content Planner piece does not exist.");
            v.ContentId = cid;
        }
        v.UpdatedAt = _now();
        await _db.SaveChangesAsync(ct);
        return WorkResult<VideoDetailDto>.Success(await DetailAsync(v, ct), "Saved.");
    }

    public async Task<WorkResult<VideoDetailDto>> SavePlanAsync(VideoActor actor, Guid videoId, VideoPlan plan, CancellationToken ct = default)
    {
        if (!actor.CanEdit) return Fail<VideoDetailDto>(403, NeedEdit);
        var v = await _db.Videos.FirstOrDefaultAsync(x => x.VideoId == videoId, ct);
        if (v == null) return Fail<VideoDetailDto>(404, "That video is not here.");
        if (v.Status is "uploading" or "uploaded" or "transcribing") return Fail<VideoDetailDto>(409, "Wait until the video is written out, then make the plan.");
        if (v.Status == "rendering") return Fail<VideoDetailDto>(409, "It is rendering now. Save the new plan when this render is done.");
        if (plan == null) return Fail<VideoDetailDto>(400, "Send a plan.");
        if (plan.Music?.AssetId is { } mid && !await _db.VideoAssets.AnyAsync(a => a.AssetId == mid && a.Kind == "music", ct))
            return Fail<VideoDetailDto>(400, "That music track is not in Videos → Logo and music.");
        var problems = VideoRules.Tidy(plan, v.Seconds);
        if (problems.Count > 0) return Fail<VideoDetailDto>(400, string.Join(" ", problems));
        v.PlanJson = VideoRules.Write(plan);
        v.PlanVersion++;
        if (v.Status == "failed") v.Status = "ready";
        v.Error = null;
        v.UpdatedAt = _now();
        await _db.SaveChangesAsync(ct);
        return WorkResult<VideoDetailDto>.Success(await DetailAsync(v, ct), $"Plan {v.PlanVersion} saved: {VideoRules.Length(plan):0.0} s in {plan.Keep.Count} part{(plan.Keep.Count == 1 ? "" : "s")}, {string.Join(", ", plan.Shapes)}.");
    }

    public async Task<WorkResult<VideoDetailDto>> RenderAsync(VideoActor actor, Guid videoId, CancellationToken ct = default)
    {
        if (!actor.CanEdit) return Fail<VideoDetailDto>(403, NeedEdit);
        var v = await _db.Videos.FirstOrDefaultAsync(x => x.VideoId == videoId, ct);
        if (v == null) return Fail<VideoDetailDto>(404, "That video is not here.");
        if (v.Status == "rendering") return WorkResult<VideoDetailDto>.Success(await DetailAsync(v, ct), "It is rendering already.");
        if (v.Status is "uploading" or "uploaded" or "transcribing") return Fail<VideoDetailDto>(409, "Wait until the video is written out.");
        if (VideoRules.Plan(v.PlanJson) == null) return Fail<VideoDetailDto>(409, "Save a plan first.");
        var done = VideoRules.Versions(v.VersionsJson);
        if (done.Any(x => x.PlanVersion == v.PlanVersion) && !VideoRules.Feedback(v.FeedbackJson).Any(f => !f.Done))
            return Fail<VideoDetailDto>(409, $"Plan {v.PlanVersion} is rendered already (version {done.Where(x => x.PlanVersion == v.PlanVersion).Max(x => x.N)}). Change the plan to make a new version.");
        v.Status = "rendering";
        v.Error = null;
        v.WorkStartedAt = null;
        v.Attempts = 0;
        v.UpdatedAt = _now();
        await _db.SaveChangesAsync(ct);
        return WorkResult<VideoDetailDto>.Success(await DetailAsync(v, ct), "Sent to the video worker. A minute of finished video takes about a minute per shape.");
    }

    public async Task<WorkResult<VideoDetailDto>> FeedbackAsync(VideoActor actor, Guid videoId, string text, int? version, CancellationToken ct = default)
    {
        if (!actor.CanEdit && !actor.CanApprove) return Fail<VideoDetailDto>(403, NeedEdit);
        var v = await _db.Videos.FirstOrDefaultAsync(x => x.VideoId == videoId, ct);
        if (v == null) return Fail<VideoDetailDto>(404, "That video is not here.");
        var t = (text ?? string.Empty).Trim();
        if (t.Length == 0) return Fail<VideoDetailDto>(400, "Write what to change.");
        if (t.Length > 1000) return Fail<VideoDetailDto>(400, "Keep it under 1,000 letters.");
        var list = VideoRules.Feedback(v.FeedbackJson);
        list.Add(new VideoFeedback { By = actor.ViaClaude ? actor.Name + " (via Claude)" : actor.Name, At = _now(), Text = t, Version = version });
        v.FeedbackJson = VideoRules.Write(list);
        if (v.Status == "approved") { v.Status = "review"; }
        v.UpdatedAt = _now();
        await _db.SaveChangesAsync(ct);
        return WorkResult<VideoDetailDto>.Success(await DetailAsync(v, ct), "Noted. Claude reads it with the plan when making the next version.");
    }

    public async Task<WorkResult<VideoDetailDto>> SaveTextsAsync(VideoActor actor, Guid videoId, VideoTexts texts, CancellationToken ct = default)
    {
        if (!actor.CanEdit) return Fail<VideoDetailDto>(403, NeedEdit);
        var v = await _db.Videos.FirstOrDefaultAsync(x => x.VideoId == videoId, ct);
        if (v == null) return Fail<VideoDetailDto>(404, "That video is not here.");
        texts ??= new VideoTexts();
        texts.YoutubeTitle = Clip(texts.YoutubeTitle, 1000);
        texts.YoutubeDescription = Clip(texts.YoutubeDescription, 10000);
        texts.Caption = Clip(texts.Caption, 10000);
        if (texts.YoutubeTitle?.Length > 100) return Fail<VideoDetailDto>(400, "YouTube titles can be at most 100 characters.");
        if (texts.YoutubeDescription?.Length > 5000) return Fail<VideoDetailDto>(400, "YouTube descriptions can be at most 5,000 characters.");
        if (texts.Caption?.Length > 2200) return Fail<VideoDetailDto>(400, "Keep the caption to 2,200 characters (Instagram's limit).");
        texts.Tags = (texts.Tags ?? new()).Select(t => t.Trim().TrimStart('#')).Where(t => t.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Take(30).ToList();
        if (string.Join(",", texts.Tags).Length > 500) return Fail<VideoDetailDto>(400, "YouTube tags can be at most 500 characters together.");
        v.TextsJson = VideoRules.Write(texts);
        v.UpdatedAt = _now();
        await _db.SaveChangesAsync(ct);
        return WorkResult<VideoDetailDto>.Success(await DetailAsync(v, ct), "Texts saved.");
    }

    public async Task<WorkResult<VideoDetailDto>> ApproveAsync(VideoActor actor, Guid videoId, int version, CancellationToken ct = default)
    {
        if (actor.ViaClaude) return Fail<VideoDetailDto>(403, "A person approves videos, in the CMS.");
        if (!actor.CanApprove) return Fail<VideoDetailDto>(403, "Approving videos needs the Brand Studio approver role (brand.approve).");
        var v = await _db.Videos.FirstOrDefaultAsync(x => x.VideoId == videoId, ct);
        if (v == null) return Fail<VideoDetailDto>(404, "That video is not here.");
        if (v.Status == "rendering") return Fail<VideoDetailDto>(409, "Wait for this render to finish.");
        if (!VideoRules.Versions(v.VersionsJson).Any(x => x.N == version)) return Fail<VideoDetailDto>(400, $"There is no version {version}.");
        var checks = await ChecksAsync(v, VideoRules.Plan(v.PlanJson), VideoRules.Texts(v.TextsJson), ct);
        if (!checks.Ok) return Fail<VideoDetailDto>(400, checks.Must[0]);
        v.ApprovedVersion = version;
        v.ApprovedByName = actor.Name;
        v.ApprovedAt = _now();
        v.Status = "approved";
        v.UpdatedAt = _now();
        await _db.SaveChangesAsync(ct);
        return WorkResult<VideoDetailDto>.Success(await DetailAsync(v, ct), v.ContentId != null
            ? $"Version {version} approved. In the Content Planner, Send to Compose puts it on the Facebook or Instagram post."
            : $"Version {version} approved. Link it to a Content Planner piece to post it through Compose.");
    }

    public async Task<WorkResult<VideoDetailDto>> RetryAsync(VideoActor actor, Guid videoId, CancellationToken ct = default)
    {
        if (!actor.CanEdit) return Fail<VideoDetailDto>(403, NeedEdit);
        var v = await _db.Videos.FirstOrDefaultAsync(x => x.VideoId == videoId, ct);
        if (v == null) return Fail<VideoDetailDto>(404, "That video is not here.");
        if (v.Status != "failed") return Fail<VideoDetailDto>(409, "Only a video that failed can be tried again.");
        if (v.PartsIn < VideoRules.Parts(v.SourceBytes)) return Fail<VideoDetailDto>(409, "The upload did not finish. Upload the recording again.");
        var plan = VideoRules.Plan(v.PlanJson);
        // Not read yet, or not written out and no plan: start again from the upload; otherwise render the plan.
        v.Status = v.Width == 0 || (v.TranscriptJson == null && plan == null) ? "uploaded" : plan != null ? "rendering" : "ready";
        v.Error = null;
        v.WorkStartedAt = null;
        v.Attempts = 0;
        v.UpdatedAt = _now();
        await _db.SaveChangesAsync(ct);
        return WorkResult<VideoDetailDto>.Success(await DetailAsync(v, ct), "Sent to the video worker again.");
    }

    // ───────────────────────────── Files ─────────────────────────────

    public async Task<(Stream Content, string Mime, string Name)?> OpenFileAsync(Guid videoId, string key, CancellationToken ct = default)
    {
        var v = await _db.Videos.AsNoTracking().FirstOrDefaultAsync(x => x.VideoId == videoId, ct);
        if (v == null || string.IsNullOrEmpty(key)) return null;
        var version = VideoRules.Versions(v.VersionsJson).FirstOrDefault(x => x.Key == key || x.PosterKey == key);
        if (version == null) return null;
        var poster = version.PosterKey == key;
        var stream = await _files.OpenAsync(key);
        return (stream, poster ? "image/jpeg" : "video/mp4", $"{VideoRules.Slug(v.Title)}-v{version.N}-{version.Shape}{(poster ? ".jpg" : ".mp4")}");
    }

    public async Task<List<VideoAssetDto>> AssetsAsync(CancellationToken ct = default) =>
        await _db.VideoAssets.AsNoTracking().OrderBy(a => a.Kind).ThenBy(a => a.Name)
            .Select(a => new VideoAssetDto { AssetId = a.AssetId, Kind = a.Kind, Brand = a.Brand, Name = a.Name, Bytes = a.Bytes, CreatedAt = a.CreatedAt })
            .ToListAsync(ct);

    public async Task<WorkResult<VideoAssetDto>> AddAssetAsync(VideoActor actor, string kind, string? brand, string name, Stream content, string mime, long size, CancellationToken ct = default)
    {
        if (!actor.CanEdit || actor.ViaClaude) return Fail<VideoAssetDto>(403, NeedEdit);
        if (!_files.IsConfigured) return Fail<VideoAssetDto>(503, "File storage is not set up on this server.");
        string ext;
        if (kind == "logo")
        {
            if (mime != "image/png") return Fail<VideoAssetDto>(400, "Upload the logo as a PNG with a clear background.");
            if (brand == null || !VideoRules.Brands.Contains(brand)) return Fail<VideoAssetDto>(400, "Choose whose logo it is.");
            if (size > 5 * 1024 * 1024) return Fail<VideoAssetDto>(400, "Logos can be at most 5 MB.");
            ext = ".png";
        }
        else if (kind == "music")
        {
            ext = mime switch { "audio/mpeg" or "audio/mp3" => ".mp3", "audio/mp4" or "audio/x-m4a" or "audio/aac" => ".m4a", "audio/wav" or "audio/x-wav" => ".wav", _ => "" };
            if (ext.Length == 0) return Fail<VideoAssetDto>(400, "Upload music as MP3, M4A or WAV.");
            if (size > 40 * 1024 * 1024) return Fail<VideoAssetDto>(400, "Music can be at most 40 MB.");
            brand = null;
        }
        else return Fail<VideoAssetDto>(400, "Upload a logo or music.");
        var a = new VideoAsset
        {
            AssetId = Guid.NewGuid(), Kind = kind, Brand = brand, Name = Clip(Path.GetFileNameWithoutExtension(name), 200) ?? kind,
            Bytes = size, CreatedByName = actor.Name, CreatedAt = _now(),
        };
        a.FileKey = VideoRules.AssetKey(kind, a.AssetId, ext);
        try { await _files.SaveAsync(a.FileKey, content, mime); }
        catch (DocStorageException ex) { return Fail<VideoAssetDto>(503, ex.Message); }
        if (kind == "logo")
            _db.VideoAssets.RemoveRange(await _db.VideoAssets.Where(x => x.Kind == "logo" && x.Brand == brand).ToListAsync(ct));
        _db.VideoAssets.Add(a);
        await _db.SaveChangesAsync(ct);
        return WorkResult<VideoAssetDto>.Success(new VideoAssetDto { AssetId = a.AssetId, Kind = a.Kind, Brand = a.Brand, Name = a.Name, Bytes = a.Bytes, CreatedAt = a.CreatedAt },
            kind == "logo" ? "Logo saved. New renders put it in the top corner." : "Music added. Choose it in a plan.");
    }

    private static string? Clip(string? s, int max)
    {
        var t = s?.Trim();
        if (string.IsNullOrEmpty(t)) return null;
        return t.Length > max ? t[..max] : t;
    }
}
