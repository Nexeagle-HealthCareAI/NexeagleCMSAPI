using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using CMSAPI.Application.Services;
using CMSAPI.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using R = CMSAPI.Application.Models.ContentPlannerRules;

namespace CMSAPI.Data.Marketing;

/// <summary>See IContentOpsService. Social → Compose does the approving, scheduling and posting of Facebook and Instagram.</summary>
public class ContentOpsService : IContentOpsService
{
    private readonly CmsDbContext _db;
    private readonly ISocialComposeService _compose;
    private readonly IContentPlannerService _planner;
    private readonly Func<DateTime> _now;

    public ContentOpsService(CmsDbContext db, ISocialComposeService compose, IContentPlannerService planner) : this(db, compose, planner, () => DateTime.UtcNow) { }

    internal ContentOpsService(CmsDbContext db, ISocialComposeService compose, IContentPlannerService planner, Func<DateTime> now)
    {
        _db = db;
        _compose = compose;
        _planner = planner;
        _now = now;
    }

    private static WorkResult<T> Fail<T>(int status, string message) => WorkResult<T>.Fail(status, message);
    private DateOnly Today() => R.IndiaDay(_now());

    // ── Checks ──────────────────────────────────────────────────────────────

    public static async Task<List<ContentGuardrails.Consent>> ConsentListAsync(CmsDbContext db, CancellationToken ct = default) =>
        (await db.ContentConsents.AsNoTracking().ToListAsync(ct))
        .Select(c => new ContentGuardrails.Consent(c.Name, Split(c.OtherNames), c.Status, c.Covers, c.Until)).ToList();

    private static List<string> Split(string? s) => (s ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    public async Task<ContentChecksDto> ChecksAsync(Guid contentId, CancellationToken ct = default)
    {
        var p = await _db.KeywordContent.AsNoTracking().FirstOrDefaultAsync(x => x.ContentId == contentId, ct);
        if (p == null) return new ContentChecksDto();
        var r = ContentGuardrails.Check(p.Title + "\n" + p.MainText, await ConsentListAsync(_db, ct), Today(), p.RecordingNote);
        return new ContentChecksDto { Must = r.Must, Should = r.Should };
    }

    // ── Due today ───────────────────────────────────────────────────────────

    public async Task<List<ContentDueDto>> DueAsync(DateOnly day, CancellationToken ct = default)
    {
        await SyncComposeAsync(ct);
        var end = R.ToUtc(day.AddDays(1), TimeOnly.MinValue);
        var now = _now();
        var due = await _db.ContentChannels.AsNoTracking()
            .Where(c => c.ScheduledAt != null && c.ScheduledAt < end && c.Status != "posted" && c.Status != "skipped"
                        && (c.Mode == "hand" || c.SocialDraftId == null))
            .OrderBy(c => c.ScheduledAt).Take(100).ToListAsync(ct);
        var ids = due.Select(c => c.ContentId).Distinct().ToList();
        var pieces = await _db.KeywordContent.AsNoTracking().Where(k => ids.Contains(k.ContentId)).ToDictionaryAsync(k => k.ContentId, ct);
        return due.Where(c => pieces.ContainsKey(c.ContentId)).Select(c => new ContentDueDto
        {
            ChannelId = c.ChannelId, ContentId = c.ContentId, Title = pieces[c.ContentId].Title, Platform = c.Platform, Label = R.PlatformLabel(c.Platform),
            When = R.IndiaText(c.ScheduledAt!.Value), Overdue = c.ScheduledAt < now, Status = c.Status,
            Action = c.Mode == "direct" && c.Platform is "facebook" or "instagram" ? "compose" : "hand",
            MainText = pieces[c.ContentId].MainText,
        }).ToList();
    }

    // ── Facebook and Instagram through Social → Compose ─────────────────────

    public async Task<WorkResult<PlannerPieceDto>> ToComposeAsync(ContentOpsActor actor, Guid channelId, CancellationToken ct = default)
    {
        if (!actor.CanEdit) return Fail<PlannerPieceDto>(403, "Sending to Compose needs \"Sort keywords, make topics and plan content\".");
        var c = await _db.ContentChannels.FirstOrDefaultAsync(x => x.ChannelId == channelId, ct);
        if (c == null) return Fail<PlannerPieceDto>(404, "That platform is not on any piece.");
        if (c.Platform is not ("facebook" or "instagram")) return Fail<PlannerPieceDto>(400, $"{R.PlatformLabel(c.Platform)} is posted by hand: copy the text, post it, then paste the link.");
        if (c.Status == "posted") return Fail<PlannerPieceDto>(409, "This is posted already.");
        var p = await _db.KeywordContent.FirstOrDefaultAsync(x => x.ContentId == c.ContentId, ct);
        if (p == null) return Fail<PlannerPieceDto>(404, "That piece is not in the plan.");
        if (string.IsNullOrWhiteSpace(p.MainText)) return Fail<PlannerPieceDto>(400, "Write the main text first.");
        var checks = ContentGuardrails.Check(p.Title + "\n" + p.MainText, await ConsentListAsync(_db, ct), Today(), p.RecordingNote);
        if (!checks.Ok) return Fail<PlannerPieceDto>(400, checks.Must[0]);

        var brand = p.Voice == "doctordekho" || p.Site == "doctordekho" ? "doctordekho" : "nexeagle";
        var accountRef = await _db.BrandChannels.AsNoTracking().Where(l => l.Channel == c.Platform && l.Brand == brand).Select(l => l.ChannelRef).FirstOrDefaultAsync(ct)
            ?? await _db.BrandChannels.AsNoTracking().Where(l => (l.Channel == "facebook" || l.Channel == "instagram") && l.Brand == brand).Select(l => l.ChannelRef).FirstOrDefaultAsync(ct);
        if (accountRef == null || !Guid.TryParse(accountRef, out var accountId))
            return Fail<PlannerPieceDto>(409, "Choose which Facebook page belongs to this brand first (Marketing → Business profile).");

        var now = _now();
        var schedule = c.ScheduledAt is { } at && at >= now.AddMinutes(15);
        // A video made for this piece and approved in Marketing → Videos goes on as a Reel (the upright version).
        var video = await ApprovedVideoAsync(_db, p.ContentId, c.Platform, ct);
        var save = new SocialDraftSave
        {
            AccountId = accountId, Title = p.Title.Length > 150 ? p.Title[..150] : p.Title,
            ToFacebook = c.Platform == "facebook", ToInstagram = c.Platform == "instagram",
            Kind = video != null ? "Reel" : c.Platform == "instagram" ? "Photo" : "Text",
            Media = video != null ? new List<SocialMediaRef> { video } : new List<SocialMediaRef>(),
            FacebookCaption = c.Platform == "facebook" ? p.MainText : null, InstagramCaption = c.Platform == "instagram" ? p.MainText : null,
            WhenMode = schedule ? "schedule" : "approved", ScheduledAt = schedule ? c.ScheduledAt : null,
        };
        var social = new SocialActor { UserId = actor.UserId ?? Guid.Empty, Name = actor.Name, CanCompose = true };
        var saved = await _compose.SaveAsync(social, c.SocialDraftId, save);
        if (!saved.Ok && c.SocialDraftId != null && saved.Status == 404) saved = await _compose.SaveAsync(social, null, save);
        if (!saved.Ok) return Fail<PlannerPieceDto>(saved.Status, "Compose did not take it: " + saved.Message);
        c.SocialDraftId = saved.Data!.DraftId;
        c.Mode = "direct";
        c.Status = "review";
        c.UpdatedAt = now;
        await _db.SaveChangesAsync(ct);
        var piece = await _planner.PieceAsync(p.ContentId, ct);
        return piece.Ok
            ? WorkResult<PlannerPieceDto>.Success(piece.Data!, video != null ? "In Social → Compose with the approved video: check it and send it for approval there."
                : c.Platform == "instagram" ? "In Social → Compose: add the picture there and send it for approval." : "In Social → Compose: check it and send it for approval there.")
            : piece;
    }

    /// <summary>
    /// The approved version of the newest approved video for a piece, as a Compose file: the upright shape for
    /// Instagram and Facebook Reels, else the square, else whatever was rendered. Null when there is none.
    /// </summary>
    public static async Task<SocialMediaRef?> ApprovedVideoAsync(CmsDbContext db, Guid contentId, string platform, CancellationToken ct = default)
    {
        var v = await db.Videos.AsNoTracking().Where(x => x.ContentId == contentId && x.ApprovedVersion != null)
            .OrderByDescending(x => x.ApprovedAt).FirstOrDefaultAsync(ct);
        if (v == null) return null;
        var versions = VideoRules.Versions(v.VersionsJson).Where(x => x.N == v.ApprovedVersion).ToList();
        var pick = versions.FirstOrDefault(x => x.Shape == "9x16") ?? versions.FirstOrDefault(x => x.Shape == "1x1") ?? versions.FirstOrDefault();
        if (pick == null || !pick.Key.StartsWith("social/media/", StringComparison.Ordinal)) return null;
        return new SocialMediaRef { Key = pick.Key, Mime = "video/mp4", Name = $"{VideoRules.Slug(v.Title)}-v{pick.N}-{pick.Shape}.mp4", Size = pick.Bytes };
    }

    public async Task<int> SyncComposeAsync(CancellationToken ct = default)
    {
        var linked = await _db.ContentChannels.Where(c => c.SocialDraftId != null && c.Status != "posted" && c.Status != "skipped").ToListAsync(ct);
        if (linked.Count == 0) return 0;
        var ids = linked.Select(c => c.SocialDraftId!.Value).ToList();
        var drafts = await _db.SocialDrafts.AsNoTracking().Where(d => ids.Contains(d.DraftId)).ToDictionaryAsync(d => d.DraftId, ct);
        var posts = await _db.SocialPosts.AsNoTracking().Where(s => s.DraftId != null && ids.Contains(s.DraftId!.Value)).ToListAsync(ct);
        var changed = 0;
        foreach (var c in linked)
        {
            if (!drafts.TryGetValue(c.SocialDraftId!.Value, out var d)) continue;
            var status = d.Status switch
            {
                "Published" => "posted",
                "Scheduled" => "scheduled",
                "AwaitingApproval" => "review",
                _ => c.Status,
            };
            if (status == c.Status) continue;
            c.Status = status;
            if (status == "posted")
            {
                var post = posts.FirstOrDefault(s => s.DraftId == d.DraftId && s.Channel == c.Platform) ?? posts.FirstOrDefault(s => s.DraftId == d.DraftId);
                c.PostedAt = d.PublishedAt ?? post?.PublishedAt ?? _now();
                c.PostUrl = post?.Permalink is { Length: <= 500 } link ? link : c.PostUrl;
            }
            if (d.ScheduledAt != null && status == "scheduled") c.ScheduledAt = d.ScheduledAt;
            c.UpdatedAt = _now();
            changed++;
        }
        if (changed > 0) await _db.SaveChangesAsync(ct);
        return changed;
    }

    // ── Results ─────────────────────────────────────────────────────────────

    public async Task<ContentResultsDto> ResultsAsync(int year, int month, CancellationToken ct = default)
    {
        await SyncComposeAsync(ct);
        var from = R.ToUtc(new DateOnly(year, month, 1), TimeOnly.MinValue);
        var to = R.ToUtc(new DateOnly(year, month, 1).AddMonths(1), TimeOnly.MinValue);
        var posted = await _db.ContentChannels.AsNoTracking().Where(c => c.Status == "posted" && c.PostedAt >= from && c.PostedAt < to).ToListAsync(ct);
        var ids = posted.Select(c => c.ContentId).Distinct().ToList();
        var pieces = await _db.KeywordContent.AsNoTracking().Where(k => ids.Contains(k.ContentId)).ToDictionaryAsync(k => k.ContentId, ct);
        var series = await _db.ContentSeries.AsNoTracking().ToDictionaryAsync(s => s.SeriesId, s => s.Name, ct);
        var draftIds = posted.Where(c => c.SocialDraftId != null).Select(c => c.SocialDraftId!.Value).ToList();
        var social = await _db.SocialPosts.AsNoTracking().Where(s => s.DraftId != null && draftIds.Contains(s.DraftId!.Value)).ToListAsync(ct);

        var rows = posted.Where(c => pieces.ContainsKey(c.ContentId)).Select(c =>
        {
            var p = pieces[c.ContentId];
            var s = c.SocialDraftId is { } did ? social.FirstOrDefault(x => x.DraftId == did && x.Channel == c.Platform) : null;
            return new ContentResultRow
            {
                ChannelId = c.ChannelId, ContentId = c.ContentId, Title = p.Title, Pillar = p.Pillar,
                Series = p.SeriesId is { } sid && series.TryGetValue(sid, out var n) ? n : null,
                Platform = c.Platform, Label = R.PlatformLabel(c.Platform), PostedAt = c.PostedAt, PostUrl = c.PostUrl,
                Views = s?.Views ?? c.Views, Likes = s?.Likes ?? c.Likes, Comments = s?.Comments ?? c.Comments, Shares = s?.Shares ?? c.Shares,
                Clicks = c.Clicks, DoctorComments = c.DoctorComments,
                Source = s != null ? "social" : c.ResultsAt != null ? "typed" : "none",
            };
        }).OrderByDescending(r => r.PostedAt).ToList();

        var joins = await _db.DriveJoins.AsNoTracking().Where(j => j.JoinedAt >= from && j.JoinedAt < to && j.Platform != null)
            .GroupBy(j => j.Platform!).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);

        ContentResultTotal Total(string key, string label, IEnumerable<ContentResultRow> list, int joined = 0)
        {
            var l = list.ToList();
            return new ContentResultTotal
            {
                Key = key, Label = label, Posts = l.Count, Views = l.Sum(r => r.Views ?? 0),
                Engagement = l.Sum(r => (r.Likes ?? 0) + (r.Comments ?? 0) + (r.Shares ?? 0)),
                DoctorComments = l.Sum(r => r.DoctorComments ?? 0), Clicks = l.Sum(r => r.Clicks ?? 0), Joined = joined,
            };
        }

        var platforms = rows.Select(r => r.Platform).Concat(joins.Keys.Where(R.IsPlatform)).Distinct()
            .Select(k => Total(k, R.PlatformLabel(k), rows.Where(r => r.Platform == k), joins.GetValueOrDefault(k)))
            .OrderByDescending(t => t.Joined).ThenByDescending(t => t.Views).ToList();
        return new ContentResultsDto
        {
            Month = $"{year:D4}-{month:D2}", Posts = rows, ByPlatform = platforms,
            ByPillar = R.Pillars.Select(p => Total(p.Key, p.Name, rows.Where(r => r.Pillar == p.Key))).Where(t => t.Posts > 0).ToList(),
            BySeries = rows.Where(r => r.Series != null).GroupBy(r => r.Series!).Select(g => Total(g.Key, g.Key, g)).OrderByDescending(t => t.Views).ToList(),
            Missing = rows.Count(r => r.Source == "none"),
        };
    }

    public async Task<WorkResult<ContentResultRow>> SaveResultsAsync(ContentOpsActor actor, Guid channelId, ContentResultSave save, CancellationToken ct = default)
    {
        if (!actor.CanEdit) return Fail<ContentResultRow>(403, "Recording results needs \"Sort keywords, make topics and plan content\".");
        var c = await _db.ContentChannels.FirstOrDefaultAsync(x => x.ChannelId == channelId, ct);
        if (c == null) return Fail<ContentResultRow>(404, "That platform is not on any piece.");
        if (c.Status != "posted") return Fail<ContentResultRow>(400, "Results are recorded once it is posted.");
        if (c.SocialDraftId != null) return Fail<ContentResultRow>(400, "Facebook and Instagram results come from Social on their own.");
        foreach (var v in new[] { save.Views, save.Likes, save.Comments, save.Shares, save.Clicks, save.DoctorComments })
            if (v is < 0 or > 100_000_000) return Fail<ContentResultRow>(400, "Numbers are between 0 and 100,000,000.");
        c.Views = save.Views ?? c.Views; c.Likes = save.Likes ?? c.Likes; c.Comments = save.Comments ?? c.Comments;
        c.Shares = save.Shares ?? c.Shares; c.Clicks = save.Clicks ?? c.Clicks; c.DoctorComments = save.DoctorComments ?? c.DoctorComments;
        c.ResultsAt = _now();
        c.ResultsBy = actor.ViaClaude ? actor.Name + " (via Claude)" : actor.Name;
        await _db.SaveChangesAsync(ct);
        var p = await _db.KeywordContent.AsNoTracking().FirstAsync(k => k.ContentId == c.ContentId, ct);
        return WorkResult<ContentResultRow>.Success(new ContentResultRow
        {
            ChannelId = c.ChannelId, ContentId = c.ContentId, Title = p.Title, Pillar = p.Pillar, Platform = c.Platform, Label = R.PlatformLabel(c.Platform),
            PostedAt = c.PostedAt, PostUrl = c.PostUrl, Views = c.Views, Likes = c.Likes, Comments = c.Comments, Shares = c.Shares, Clicks = c.Clicks,
            DoctorComments = c.DoctorComments, Source = "typed",
        }, "Saved.");
    }

    // ── Consent register ────────────────────────────────────────────────────

    private ContentConsentDto Dto(ContentConsent c)
    {
        var covers = Split(c.Covers);
        return new ContentConsentDto
        {
            ConsentId = c.ConsentId, Name = c.Name, OtherNames = Split(c.OtherNames), Kind = c.Kind, Covers = covers, Status = c.Status, Until = c.Until,
            LetterDocId = c.LetterDocId, Notes = c.Notes, UpdatedBy = c.UpdatedByName, UpdatedAt = c.UpdatedAt,
            MayName = c.Status == "agreed" && covers.Contains("name") && (c.Until == null || c.Until >= Today()),
        };
    }

    public async Task<List<ContentConsentDto>> ConsentsAsync(CancellationToken ct = default) =>
        (await _db.ContentConsents.AsNoTracking().OrderBy(c => c.Name).ToListAsync(ct)).Select(Dto).ToList();

    public async Task<WorkResult<ContentConsentDto>> SaveConsentAsync(ContentOpsActor actor, Guid? consentId, ContentConsentSave save, CancellationToken ct = default)
    {
        if (!actor.CanEdit) return Fail<ContentConsentDto>(403, "Changing the consent register needs \"Sort keywords, make topics and plan content\".");
        var name = save.Name?.Trim() ?? string.Empty;
        if (name.Length < 3 || name.Length > 200) return Fail<ContentConsentDto>(400, "Write the name as it would appear in a post (3 to 200 characters).");
        var kind = save.Kind?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!ContentGuardrails.Kinds.Contains(kind)) return Fail<ContentConsentDto>(400, "Kind is hospital, centre, doctor or person.");
        var status = save.Status?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!ContentGuardrails.Statuses.Contains(status)) return Fail<ContentConsentDto>(400, "Status is asked, agreed, refused or withdrawn.");
        var covers = (save.Covers ?? new() { "name" }).Select(x => x.Trim().ToLowerInvariant()).Where(x => x.Length > 0).Distinct().ToList();
        if (covers.Count == 0 || covers.Any(x => !ContentGuardrails.CoverItems.Contains(x))) return Fail<ContentConsentDto>(400, "Covers is any of name, logo, photos, video, quote, numbers.");
        var others = string.Join(",", (save.OtherNames ?? new()).Select(x => x.Trim()).Where(x => x.Length >= 3).Distinct());
        if (others.Length > 400) return Fail<ContentConsentDto>(400, "Other names can be up to 400 characters together.");
        if (save.Notes?.Length > 1000) return Fail<ContentConsentDto>(400, "Notes can be up to 1,000 characters.");
        if (status == "agreed" && save.LetterDocId == null && actor.ViaClaude)
            return Fail<ContentConsentDto>(400, "Claude records an agreement only with its signed letter in Docs (letter_doc_id).");
        if (await _db.ContentConsents.AnyAsync(c => c.Name == name && c.ConsentId != consentId, ct)) return Fail<ContentConsentDto>(409, $"\"{name}\" is in the register already.");

        var now = _now();
        ContentConsent? row;
        if (consentId is { } id)
        {
            row = await _db.ContentConsents.FirstOrDefaultAsync(c => c.ConsentId == id, ct);
            if (row == null) return Fail<ContentConsentDto>(404, "That entry is not in the register.");
        }
        else
        {
            row = new ContentConsent { ConsentId = Guid.NewGuid(), CreatedAt = now };
            _db.ContentConsents.Add(row);
        }
        row.Name = name; row.OtherNames = others.Length == 0 ? null : others; row.Kind = kind; row.Covers = string.Join(",", covers);
        row.Status = status; row.Until = save.Until; row.LetterDocId = save.LetterDocId; row.Notes = string.IsNullOrWhiteSpace(save.Notes) ? null : save.Notes.Trim();
        row.UpdatedByName = actor.ViaClaude ? actor.Name + " (via Claude)" : actor.Name;
        row.UpdatedAt = now;
        await _db.SaveChangesAsync(ct);
        return WorkResult<ContentConsentDto>.Success(Dto(row), "Saved.");
    }
}
