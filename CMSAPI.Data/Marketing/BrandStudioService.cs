using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using CMSAPI.Application.Services;
using CMSAPI.Data.Google;
using System.Text.RegularExpressions;
using CMSAPI.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace CMSAPI.Data.Marketing;

/// <summary>
/// Marketing → Brand Studio. The rules are StudioRules; this keeps the Question Bank (from Keywords and the enquiry
/// inboxes, counted by words only), the one answer per question with its review, and each channel's post. Facebook and
/// Instagram go to Social → Compose as a draft (a person adds the picture and approves it there); Google Business
/// Profile posts go through Google once the answer is approved; the rest are copied and posted by hand.
/// </summary>
public class BrandStudioService : IBrandStudioService
{
    private readonly CmsDbContext _db;
    private readonly ISocialComposeService _compose;
    private readonly IGoogleApi _google;
    private readonly GoogleKeys _googleKeys;
    private readonly Func<DateTime> _now;

    public BrandStudioService(CmsDbContext db, ISocialComposeService compose, IGoogleApi google, GoogleKeys googleKeys)
        : this(db, compose, google, googleKeys, () => DateTime.UtcNow) { }

    internal BrandStudioService(CmsDbContext db, ISocialComposeService compose, IGoogleApi google, GoogleKeys googleKeys, Func<DateTime> now)
    {
        _db = db;
        _compose = compose;
        _google = google;
        _googleKeys = googleKeys;
        _now = now;
    }

    private static WorkResult<T> No<T>(int status, string message) => WorkResult<T>.Fail(status, message);

    private static List<string> Split(string sources) =>
        sources.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    private static StudioQuestionDto Dto(BrandQuestion q, List<BrandPiece> pieces, IReadOnlyDictionary<Guid, string>? series = null) => new()
    {
        QuestionId = q.QuestionId, Brand = q.Brand, Question = q.Question, Language = q.Language, IsHealth = q.IsHealth, Sources = Split(q.Sources),
        Searches = q.Searches, Asked = q.Asked, Score = q.Score, Status = q.Status, SkipReason = q.SkipReason, UpdatedAt = q.UpdatedAt,
        Kind = q.Kind, Pillar = q.Pillar, SeriesId = q.SeriesId, Voice = q.Voice, WeekStart = q.WeekStart, ContentId = q.ContentId,
        SeriesName = q.SeriesId is { } sid && series != null && series.TryGetValue(sid, out var sn) ? sn : null,
        Pieces = pieces.Count(p => p.Status != "Skipped"), Posted = pieces.Count(p => p.Status is "Posted" or "InCompose"),
    };

    private async Task<Dictionary<Guid, string>> SeriesNamesAsync() =>
        await _db.ContentSeries.AsNoTracking().ToDictionaryAsync(x => x.SeriesId, x => x.Name);

    /// <summary>Checks pillar, series, voice and week and writes them on the row; null when they are fine.</summary>
    private async Task<string?> ApplyPlanAsync(BrandQuestion q, StudioPlanFields f)
    {
        var pillar = string.IsNullOrWhiteSpace(f.Pillar) ? null : f.Pillar.Trim().ToLowerInvariant();
        if (pillar != null && !StudioRules.Pillars.Contains(pillar)) return "Pillar is one of " + string.Join(", ", StudioRules.Pillars) + ".";
        var voice = string.IsNullOrWhiteSpace(f.Voice) ? null : f.Voice.Trim().ToLowerInvariant();
        if (voice != null && !StudioRules.Voices.Contains(voice)) return "Voice is one of " + string.Join(", ", StudioRules.Voices) + ".";
        if (f.SeriesId is { } sid && !await _db.ContentSeries.AnyAsync(x => x.SeriesId == sid)) return "That series is not in the Content Planner.";
        q.Pillar = pillar;
        q.Voice = voice;
        q.SeriesId = f.SeriesId;
        q.WeekStart = f.WeekStart is { } d ? d.AddDays(-(((int)d.DayOfWeek + 6) % 7)) : null;
        return null;
    }

    /// <summary>Who may approve this answer: a doctor or editor for Doctor Dekho health answers, a manager for the rest.</summary>
    private static bool MayApprove(StudioActor a, BrandQuestion q) => !a.ViaClaude && (q.IsHealth ? a.CanApproveHealth : a.CanApprove || a.CanApproveHealth);

    // ── Questions ────────────────────────────────────────────────────────────

    public async Task<WorkResult<StudioListDto>> QuestionsAsync(StudioActor actor, string brand, string? status, string? search)
    {
        if (!StudioRules.Brands.Contains(brand)) return No<StudioListDto>(400, "Choose Doctor Dekho or NexEagle.");
        var all = await _db.BrandQuestions.AsNoTracking().Where(q => q.Brand == brand).ToListAsync();
        var counts = StudioRules.QuestionStatuses.ToDictionary(s => s, s => all.Count(q => q.Status == s));
        IEnumerable<BrandQuestion> rows = all;
        rows = status switch
        {
            null or "" or "open" => rows.Where(q => q.Status is not ("Done" or "Skipped")),
            "all" => rows,
            _ => rows.Where(q => q.Status == status),
        };
        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = StudioRules.Normalize(search);
            rows = rows.Where(q => q.Normalized.Contains(s, StringComparison.Ordinal));
        }
        var list = rows.OrderByDescending(q => q.Status == "Review").ThenByDescending(q => q.Score).ThenByDescending(q => q.UpdatedAt).Take(300).ToList();
        var ids = list.Select(q => q.QuestionId).ToList();
        var pieces = await _db.BrandPieces.AsNoTracking().Where(p => ids.Contains(p.QuestionId)).ToListAsync();
        var series = await SeriesNamesAsync();
        return WorkResult<StudioListDto>.Success(new StudioListDto
        {
            Items = list.Select(q => Dto(q, pieces.Where(p => p.QuestionId == q.QuestionId).ToList(), series)).ToList(),
            Counts = counts,
            RefreshedAt = all.Where(q => q.AddedByName == null).Select(q => (DateTime?)q.UpdatedAt).Max(),
        });
    }

    private string? Link(BrandQuestion q) =>
        string.IsNullOrWhiteSpace(q.LinkPath) ? null
            : q.LinkPath.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? q.LinkPath
            : WebsiteRules.DefaultBase(q.Brand) + (q.LinkPath.StartsWith('/') ? q.LinkPath : "/" + q.LinkPath);

    private async Task<StudioDetailDto> DetailAsync(StudioActor actor, BrandQuestion q)
    {
        var answer = await _db.BrandAnswers.AsNoTracking().FirstOrDefaultAsync(a => a.QuestionId == q.QuestionId);
        var pieces = await _db.BrandPieces.AsNoTracking().Where(p => p.QuestionId == q.QuestionId).ToListAsync();
        var related = new List<StudioKeywordDto>();
        if (q.TopicId != null)
        {
            related = (await _db.Keywords.AsNoTracking()
                    .Where(k => k.TopicId == q.TopicId && k.Status == "active" && k.KeywordId != q.KeywordId)
                    .OrderByDescending(k => k.AvgMonthlySearches).Take(12)
                    .Select(k => new { k.Text, k.AvgMonthlySearches }).ToListAsync())
                .Select(k => new StudioKeywordDto { Text = k.Text, Searches = k.AvgMonthlySearches }).ToList();
        }

        StudioAnswerDto? a = null;
        if (answer != null)
        {
            var check = StudioRules.CheckAnswer(answer.Body, q.IsHealth);
            a = new StudioAnswerDto
            {
                Body = answer.Body, SourcesText = answer.SourcesText, Status = answer.Status, WrittenBy = answer.WrittenByName, ReviewNote = answer.ReviewNote,
                ApprovedBy = answer.ApprovedByName, ApprovedAt = answer.ApprovedAt, UpdatedAt = answer.UpdatedAt, Must = check.Must, Should = check.Should,
            };
            if (q.IsHealth && string.IsNullOrWhiteSpace(answer.SourcesText)) a.Should.Add("Name where the facts come from.");
            if (q.Brand == "nexeagle")
            {
                var g = ContentGuardrails.Check(answer.Body, await ContentOpsService.ConsentListAsync(_db), DateOnly.FromDateTime(_now().AddHours(5.5)));
                a.Must.AddRange(g.Must);
                a.Should.AddRange(g.Should);
            }
        }

        var out_ = new List<StudioPieceDto>();
        foreach (var c in StudioRules.ChannelsFor(q.Brand))
        {
            var p = pieces.FirstOrDefault(x => x.Channel == c.Id);
            var extra = StudioRules.ReadAll(p?.ExtraJson, p?.Title, p?.Body ?? string.Empty);
            var (heads, descs) = (extra.Headlines, extra.Descriptions);
            var dto = new StudioPieceDto
            {
                PieceId = p?.PieceId, Channel = c.Id, Label = c.Label, Way = c.Way, Max = c.Max, TitleMax = c.TitleMax, Hint = c.Hint,
                Title = p?.Title, Body = p?.Body ?? string.Empty, Headlines = heads, Descriptions = descs, Tags = extra.Tags, Caption = extra.Caption,
                Status = p?.Status ?? "None",
                SocialDraftId = p?.SocialDraftId, PostedUrl = p?.PostedUrl, PostedAt = p?.PostedAt, PostedBy = p?.PostedByName, Error = p?.Error,
                WrittenBy = p?.WrittenByName,
            };
            if (p != null)
            {
                var check = StudioRules.CheckPiece(c.Id, extra, q.IsHealth);
                dto.Must = check.Must;
                dto.Should = check.Should;
            }
            out_.Add(dto);
        }

        return new StudioDetailDto
        {
            Question = Dto(q, pieces, await SeriesNamesAsync()), Link = Link(q), Related = related, Guidance = StudioRules.Guidance(q.IsHealth), Answer = a, Pieces = out_,
            CanApprove = MayApprove(actor, q), CanPost = MayApprove(actor, q),
        };
    }

    public async Task<WorkResult<StudioDetailDto>> QuestionAsync(StudioActor actor, Guid questionId)
    {
        var q = await _db.BrandQuestions.AsNoTracking().FirstOrDefaultAsync(x => x.QuestionId == questionId);
        return q == null ? No<StudioDetailDto>(404, "This question does not exist.") : WorkResult<StudioDetailDto>.Success(await DetailAsync(actor, q));
    }

    public async Task<WorkResult<StudioQuestionDto>> AddAsync(StudioActor actor, StudioAddRequest request)
    {
        if (!actor.CanWrite) return No<StudioQuestionDto>(403, "Adding questions needs \"Write in Brand Studio\".");
        if (!StudioRules.Brands.Contains(request.Brand)) return No<StudioQuestionDto>(400, "Choose Doctor Dekho or NexEagle.");
        var kind = string.IsNullOrWhiteSpace(request.Kind) ? "question" : request.Kind.Trim().ToLowerInvariant();
        if (!StudioRules.Kinds.Contains(kind)) return No<StudioQuestionDto>(400, "Kind is question or idea.");
        var what = kind == "idea" ? "idea" : "question";
        var text = (request.Question ?? string.Empty).Trim();
        if (text.Length < 8) return No<StudioQuestionDto>(400, $"Write the {what}.");
        if (text.Length > 300) return No<StudioQuestionDto>(400, $"A {what} can be at most 300 characters.");
        var norm = StudioRules.Normalize(text);
        var found = await _db.BrandQuestions.FirstOrDefaultAsync(q => q.Brand == request.Brand && q.Normalized == norm);
        var now = _now();
        if (found != null)
        {
            if (found.Status == "Skipped") { found.Status = "New"; found.SkipReason = null; found.UpdatedAt = now; await _db.SaveChangesAsync(); }
            return WorkResult<StudioQuestionDto>.Success(Dto(found, new(), await SeriesNamesAsync()), $"This {(found.Kind == "idea" ? "idea" : "question")} is already in the bank.");
        }
        var row = new BrandQuestion
        {
            QuestionId = Guid.NewGuid(), Brand = request.Brand, Kind = kind,
            Question = kind == "idea" ? StudioRules.DisplayIdea(text) : StudioRules.Display(text), Normalized = norm,
            Language = Regex.IsMatch(text, @"\p{IsDevanagari}") ? "hi" : "en",
            IsHealth = StudioRules.IsHealth(request.Brand, text), Sources = actor.ViaClaude ? "claude" : "team", Score = 0, Status = "New",
            AddedByName = actor.ViaClaude ? actor.Name + " (via Claude)" : actor.Name, CreatedAt = now, UpdatedAt = now,
        };
        var bad = await ApplyPlanAsync(row, request);
        if (bad != null) return No<StudioQuestionDto>(400, bad);
        _db.BrandQuestions.Add(row);
        await _db.SaveChangesAsync();
        return WorkResult<StudioQuestionDto>.Success(Dto(row, new(), await SeriesNamesAsync()), "Added.");
    }

    public async Task<WorkResult<StudioDetailDto>> SavePlanAsync(StudioActor actor, Guid questionId, StudioPlanFields fields)
    {
        if (!actor.CanWrite) return No<StudioDetailDto>(403, "This needs \"Write in Brand Studio\".");
        var q = await _db.BrandQuestions.FirstOrDefaultAsync(x => x.QuestionId == questionId);
        if (q == null) return No<StudioDetailDto>(404, "This question does not exist.");
        var bad = await ApplyPlanAsync(q, fields);
        if (bad != null) return No<StudioDetailDto>(400, bad);
        q.UpdatedAt = _now();
        await _db.SaveChangesAsync();
        return WorkResult<StudioDetailDto>.Success(await DetailAsync(actor, q), "Saved.");
    }

    /// <summary>
    /// Makes (or updates) the Content Planner piece for this question or idea: title, pillar, series, voice and week, the
    /// answer as its main text, and a platform for each channel with a post written. Times and statuses already set in
    /// the planner are kept; a new platform has no time yet. Nothing is posted.
    /// </summary>
    public async Task<WorkResult<StudioDetailDto>> ToPlannerAsync(StudioActor actor, Guid questionId, IContentPlannerService planner)
    {
        if (!actor.CanWrite) return No<StudioDetailDto>(403, "This needs \"Write in Brand Studio\".");
        if (!actor.CanPlan) return No<StudioDetailDto>(403, "Adding to the Content Planner needs \"Edit keywords\".");
        var q = await _db.BrandQuestions.FirstOrDefaultAsync(x => x.QuestionId == questionId);
        if (q == null) return No<StudioDetailDto>(404, "This question does not exist.");
        var answer = await _db.BrandAnswers.AsNoTracking().FirstOrDefaultAsync(a => a.QuestionId == questionId);
        var written = await _db.BrandPieces.AsNoTracking().Where(p => p.QuestionId == questionId && p.Status != "Skipped").Select(p => p.Channel).ToListAsync();
        var platforms = written.Select(StudioRules.PlannerPlatform).Where(p => p != null).Select(p => p!).Distinct().ToList();
        var who = new ContentActor { UserId = actor.UserId, CanEdit = true, ViaClaude = actor.ViaClaude };

        PlannerPieceDto? old = null;
        if (q.ContentId is { } cid)
        {
            var r = await planner.PieceAsync(cid);
            if (r.Ok) old = r.Data;
        }
        var channels = new List<PlannerChannelSave>();
        if (old != null)
            channels.AddRange(old.Channels.Select(c => new PlannerChannelSave { Platform = c.Platform, When = c.When, Mode = c.Mode, Status = c.Status == "posted" ? null : c.Status }));
        foreach (var p in platforms.Where(p => old == null || old.Channels.All(c => c.Platform != p)))
            channels.Add(new PlannerChannelSave { Platform = p });

        var save = new PlannerPieceSave
        {
            Site = q.Brand, Kind = old == null ? "social" : null, Title = q.Question, Stage = old == null ? (answer == null ? "idea" : "writing") : null,
            Pillar = q.Pillar ?? old?.Pillar, SeriesId = q.SeriesId ?? old?.SeriesId, Voice = q.Voice ?? old?.Voice, WeekStart = q.WeekStart ?? old?.WeekStart,
            MainText = answer?.Body ?? old?.MainText, RecordingNote = old?.RecordingNote, OwnerUserId = old?.OwnerUserId, DueDate = old?.DueDate,
            Channels = channels,
        };
        var saved = await planner.SavePieceAsync(who, old?.ContentId, save);
        if (!saved.Ok) return No<StudioDetailDto>(saved.Status, saved.Message ?? "The Content Planner did not take it.");
        q.ContentId = saved.Data!.ContentId;
        q.UpdatedAt = _now();
        await _db.SaveChangesAsync();
        return WorkResult<StudioDetailDto>.Success(await DetailAsync(actor, q), old == null ? "Added to the Content Planner." : "Updated in the Content Planner.");
    }

    public async Task<WorkResult<StudioQuestionDto>> SkipAsync(StudioActor actor, Guid questionId, string? reason, bool skip)
    {
        if (!actor.CanWrite) return No<StudioQuestionDto>(403, "This needs \"Write in Brand Studio\".");
        var q = await _db.BrandQuestions.FirstOrDefaultAsync(x => x.QuestionId == questionId);
        if (q == null) return No<StudioQuestionDto>(404, "This question does not exist.");
        if (skip)
        {
            if (q.Status is "Approved" or "Done") return No<StudioQuestionDto>(409, "This answer is approved; it stays in the bank.");
            q.Status = "Skipped";
            q.SkipReason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim()[..Math.Min(200, reason.Trim().Length)];
        }
        else if (q.Status == "Skipped")
        {
            var answer = await _db.BrandAnswers.AsNoTracking().FirstOrDefaultAsync(a => a.QuestionId == q.QuestionId);
            q.Status = answer == null ? "New" : answer.Status == "Review" ? "Review" : "Writing";
            q.SkipReason = null;
        }
        q.UpdatedAt = _now();
        await _db.SaveChangesAsync();
        return WorkResult<StudioQuestionDto>.Success(Dto(q, new()), skip ? "Skipped." : "Back in the list.");
    }

    // ── Answer ───────────────────────────────────────────────────────────────

    public async Task<WorkResult<StudioDetailDto>> SaveAnswerAsync(StudioActor actor, Guid questionId, StudioAnswerSave request)
    {
        if (!actor.CanWrite) return No<StudioDetailDto>(403, "Writing answers needs \"Write in Brand Studio\".");
        var q = await _db.BrandQuestions.FirstOrDefaultAsync(x => x.QuestionId == questionId);
        if (q == null) return No<StudioDetailDto>(404, "This question does not exist.");
        if (q.Status == "Skipped") return No<StudioDetailDto>(409, "This question was skipped; bring it back first.");
        var body = (request.Body ?? string.Empty).Trim();
        if (body.Length > 4000) return No<StudioDetailDto>(400, "The answer can be at most 4,000 characters.");
        var check = StudioRules.CheckAnswer(body, q.IsHealth);
        if (request.Submit && !check.Ok) return No<StudioDetailDto>(400, check.Must[0]);
        var sources = string.IsNullOrWhiteSpace(request.SourcesText) ? null : request.SourcesText.Trim();
        if (sources?.Length > 1000) return No<StudioDetailDto>(400, "The sources can be at most 1,000 characters.");

        var now = _now();
        var a = await _db.BrandAnswers.FirstOrDefaultAsync(x => x.QuestionId == questionId);
        if (a == null)
        {
            a = new BrandAnswer { AnswerId = Guid.NewGuid(), QuestionId = questionId, CreatedAt = now };
            _db.BrandAnswers.Add(a);
        }
        var changed = a.Body != body || a.SourcesText != sources;
        if (a.Status == "Approved" && !changed && !request.Submit)
            return WorkResult<StudioDetailDto>.Success(await DetailAsync(actor, q), "Nothing changed.");

        a.Body = body;
        a.SourcesText = sources;
        if (changed || a.WrittenByName == null)
        {
            a.WrittenByUserId = actor.UserId;
            a.WrittenByName = actor.ViaClaude ? actor.Name + " (via Claude)" : actor.Name;
        }
        if (changed && a.Status == "Approved")
        {
            // A change to an approved answer is read again before anything else goes out.
            a.ApprovedByUserId = null;
            a.ApprovedByName = null;
            a.ApprovedAt = null;
        }
        a.Status = request.Submit ? "Review" : changed || a.Status != "Review" ? "Draft" : a.Status;
        if (request.Submit) a.ReviewNote = null;
        a.UpdatedAt = now;
        q.Status = a.Status == "Review" ? "Review" : "Writing";
        q.UpdatedAt = now;
        await _db.SaveChangesAsync();
        return WorkResult<StudioDetailDto>.Success(await DetailAsync(actor, q), request.Submit ? "Sent for review." : "Saved.");
    }

    public async Task<WorkResult<StudioDetailDto>> ReviewAsync(StudioActor actor, Guid questionId, StudioReviewRequest request)
    {
        var q = await _db.BrandQuestions.FirstOrDefaultAsync(x => x.QuestionId == questionId);
        if (q == null) return No<StudioDetailDto>(404, "This question does not exist.");
        if (!MayApprove(actor, q))
            return No<StudioDetailDto>(403, q.IsHealth
                ? "Health answers are approved by a doctor or a Health Wiki editor (\"Approve health answers\")."
                : "Approving needs \"Approve Brand Studio answers\".");
        var a = await _db.BrandAnswers.FirstOrDefaultAsync(x => x.QuestionId == questionId);
        if (a == null || a.Status != "Review") return No<StudioDetailDto>(409, "This answer is not waiting for review.");
        var now = _now();
        if (request.Approve)
        {
            var check = StudioRules.CheckAnswer(a.Body, q.IsHealth);
            if (!check.Ok) return No<StudioDetailDto>(400, check.Must[0]);
            if (q.Brand == "nexeagle")
            {
                var g = ContentGuardrails.Check(a.Body, await ContentOpsService.ConsentListAsync(_db), DateOnly.FromDateTime(now.AddHours(5.5)));
                if (!g.Ok) return No<StudioDetailDto>(400, g.Must[0]);
            }
            a.Status = "Approved";
            a.ApprovedByUserId = actor.UserId;
            a.ApprovedByName = actor.Name;
            a.ApprovedAt = now;
            a.ReviewNote = null;
            q.Status = "Approved";
        }
        else
        {
            var note = (request.Note ?? string.Empty).Trim();
            if (note.Length == 0) return No<StudioDetailDto>(400, "Say what to change.");
            a.Status = "SentBack";
            a.ReviewNote = note[..Math.Min(1000, note.Length)];
            q.Status = "Writing";
        }
        a.UpdatedAt = now;
        q.UpdatedAt = now;
        await _db.SaveChangesAsync();
        return WorkResult<StudioDetailDto>.Success(await DetailAsync(actor, q), request.Approve ? "Approved." : "Sent back.");
    }

    // ── Channel posts ────────────────────────────────────────────────────────

    public async Task<WorkResult<StudioDetailDto>> SavePieceAsync(StudioActor actor, Guid questionId, string channel, StudioPieceSave request)
    {
        if (!actor.CanWrite) return No<StudioDetailDto>(403, "Writing posts needs \"Write in Brand Studio\".");
        var c = StudioRules.ChannelOf(channel);
        if (c == null) return No<StudioDetailDto>(404, "There is no such channel.");
        var q = await _db.BrandQuestions.FirstOrDefaultAsync(x => x.QuestionId == questionId);
        if (q == null) return No<StudioDetailDto>(404, "This question does not exist.");
        if (!c.For(q.Brand)) return No<StudioDetailDto>(400, $"{c.Label} is not a channel for this brand.");
        var x = new StudioRules.Piece
        {
            Title = request.Title?.Trim(), Body = (request.Body ?? string.Empty).Trim(),
            Headlines = channel == "googleads" ? request.Headlines ?? new() : new(), Descriptions = channel == "googleads" ? request.Descriptions ?? new() : new(),
            Tags = channel == "ytvideo" ? request.Tags ?? new() : new(), Caption = channel == "reel" ? request.Caption?.Trim() : null,
        };
        // Only the hard limits stop a save; the rest show as checks and stop sending.
        if (x.Body.Length > c.Max && channel != "googleads") return No<StudioDetailDto>(400, $"{c.Label} takes at most {c.Max:N0} characters here.");
        if (x.Title?.Length > 300) return No<StudioDetailDto>(400, "The title is too long.");
        if (x.Headlines.Count > 15 || x.Descriptions.Count > 4) return No<StudioDetailDto>(400, "Too many headlines or descriptions.");
        if (x.Tags.Count > 50) return No<StudioDetailDto>(400, "Too many tags.");
        if (x.Caption?.Length > 3000) return No<StudioDetailDto>(400, "The caption is too long.");

        var now = _now();
        var p = await _db.BrandPieces.FirstOrDefaultAsync(r => r.QuestionId == questionId && r.Channel == channel);
        if (p?.Status == "Posted") return No<StudioDetailDto>(409, $"This is posted on {c.Label}; change it there.");
        if (p == null)
        {
            p = new BrandPiece { PieceId = Guid.NewGuid(), QuestionId = questionId, Channel = channel, CreatedAt = now };
            _db.BrandPieces.Add(p);
        }
        p.Title = c.TitleMax > 0 && !string.IsNullOrWhiteSpace(x.Title) ? x.Title : null;
        p.Body = channel == "googleads" ? string.Join("\n", x.Headlines.Concat(x.Descriptions).Select(h => h.Trim()).Where(h => h.Length > 0)) : x.Body;
        if (p.Body.Length > 4000) p.Body = p.Body[..4000];
        p.ExtraJson = channel is "googleads" or "ytvideo" or "reel" ? StudioRules.WriteExtra(x) : null;
        if (p.Status is "Skipped" or "Failed") { p.Status = "Draft"; p.Error = null; }
        p.WrittenByName = actor.ViaClaude ? actor.Name + " (via Claude)" : actor.Name;
        p.UpdatedAt = now;
        if (q.Status == "New") q.Status = "Writing";
        q.UpdatedAt = now;
        await _db.SaveChangesAsync();
        return WorkResult<StudioDetailDto>.Success(await DetailAsync(actor, q),
            p.Status == "InCompose" ? "Saved. Send it to Compose again to update the draft there." : "Saved.");
    }

    private async Task<(BrandQuestion? Q, BrandPiece? P, string? Problem, int Status)> ForSendAsync(StudioActor actor, Guid questionId, string channel)
    {
        var q = await _db.BrandQuestions.FirstOrDefaultAsync(x => x.QuestionId == questionId);
        if (q == null) return (null, null, "This question does not exist.", 404);
        if (actor.ViaClaude) return (q, null, "Posting is done by a person in the CMS.", 403);
        if (!MayApprove(actor, q))
            return (q, null, q.IsHealth ? "Posting a health answer needs \"Approve health answers\"." : "Posting needs \"Approve Brand Studio answers\".", 403);
        var a = await _db.BrandAnswers.AsNoTracking().FirstOrDefaultAsync(x => x.QuestionId == questionId);
        if (a?.Status != "Approved") return (q, null, "Approve the answer first.", 409);
        var p = await _db.BrandPieces.FirstOrDefaultAsync(r => r.QuestionId == questionId && r.Channel == channel);
        if (p == null) return (q, null, "Write this post first.", 400);
        if (p.Status == "Posted") return (q, p, "This is posted already.", 409);
        var (heads, descs) = StudioRules.ReadExtra(p.ExtraJson);
        var check = StudioRules.CheckPiece(channel, new StudioRules.Piece { Title = p.Title, Body = p.Body, Headlines = heads, Descriptions = descs }, q.IsHealth);
        if (!check.Ok) return (q, p, check.Must[0], 400);
        return (q, p, null, 200);
    }

    public async Task<WorkResult<StudioDetailDto>> SendAsync(StudioActor actor, Guid questionId, string channel)
    {
        var c = StudioRules.ChannelOf(channel);
        if (c == null) return No<StudioDetailDto>(404, "There is no such channel.");
        if (c.Way == "copy") return No<StudioDetailDto>(400, $"{c.Label} is posted by hand: copy the text, post it, then paste the link here.");
        var (q, p, problem, status) = await ForSendAsync(actor, questionId, channel);
        if (problem != null) return No<StudioDetailDto>(status, problem);
        var now = _now();

        if (c.Way == "compose")
        {
            var social = new SocialActor { UserId = actor.UserId ?? Guid.Empty, Name = actor.Name, CanCompose = true };
            var accountRef = await _db.BrandChannels.AsNoTracking()
                .Where(l => l.Channel == channel && l.Brand == q!.Brand).Select(l => l.ChannelRef).FirstOrDefaultAsync()
                ?? await _db.BrandChannels.AsNoTracking()
                    .Where(l => (l.Channel == "facebook" || l.Channel == "instagram") && l.Brand == q!.Brand).Select(l => l.ChannelRef).FirstOrDefaultAsync();
            if (accountRef == null || !Guid.TryParse(accountRef, out var accountId))
                return No<StudioDetailDto>(409, "Choose which Facebook page belongs to this brand first (Marketing → Business profile).");

            // Facebook and Instagram of one question share one Compose draft, as the Compose screen does.
            var both = await _db.BrandPieces.Where(r => r.QuestionId == questionId && (r.Channel == "facebook" || r.Channel == "instagram")).ToListAsync();
            var fb = both.FirstOrDefault(r => r.Channel == "facebook" && r.Status != "Skipped");
            var ig = both.FirstOrDefault(r => r.Channel == "instagram" && r.Status != "Skipped");
            var draftId = both.Select(r => r.SocialDraftId).FirstOrDefault(d => d != null);
            var link = Link(q!);
            var save = new SocialDraftSave
            {
                AccountId = accountId, Title = q!.Question.Length > 150 ? q.Question[..150] : q.Question,
                ToFacebook = fb != null && (channel == "facebook" || fb.Status == "InCompose"),
                ToInstagram = ig != null && (channel == "instagram" || ig.Status == "InCompose"),
                FacebookCaption = fb?.Body, InstagramCaption = ig?.Body, Link = link, WhenMode = "approved",
            };
            save.Kind = save.ToInstagram ? "Photo" : link != null ? "Link" : "Text";
            var saved = await _compose.SaveAsync(social, draftId, save);
            if (!saved.Ok && draftId != null && saved.Status == 404)
                saved = await _compose.SaveAsync(social, null, save);
            if (!saved.Ok) return No<StudioDetailDto>(saved.Status, "Compose did not take it: " + saved.Message);
            foreach (var r in new[] { fb, ig }.Where(r => r != null && (r.Channel == channel || r.Status == "InCompose")))
            {
                r!.SocialDraftId = saved.Data!.DraftId;
                r.Status = "InCompose";
                r.Error = null;
                r.PostedByName = actor.Name;
                r.UpdatedAt = now;
            }
            await DoneIfFinishedAsync(q, now);
            await _db.SaveChangesAsync();
            return WorkResult<StudioDetailDto>.Success(await DetailAsync(actor, q),
                save.ToInstagram ? "In Social → Compose: add the picture and send it for approval there." : "In Social → Compose: check it and send it for approval there.");
        }

        // Google Business Profile
        var googleRef = await _db.BrandChannels.AsNoTracking().Where(l => l.Channel == "google" && l.Brand == q!.Brand).Select(l => l.ChannelRef).FirstOrDefaultAsync();
        var account = googleRef != null && Guid.TryParse(googleRef, out var gid) ? await _db.GoogleAccounts.AsNoTracking().FirstOrDefaultAsync(g => g.AccountId == gid) : null;
        if (account?.BusinessLocationName == null || account.BusinessAccountName == null)
            return No<StudioDetailDto>(409, "Link a Google account to this brand and choose its Business Profile location first (Marketing → Business profile).");
        var client = _googleKeys.Client(account);
        if (client == null) return No<StudioDetailDto>(409, "Sign in with Google first (Google → Setup).");
        try
        {
            var url = Link(q!);
            var (name, postUrl) = await _google.CreateLocalPostAsync(client, account.BusinessAccountName, account.BusinessLocationName, p!.Body,
                q!.Brand == "doctordekho" && url != null && url.Contains("/doctor", StringComparison.OrdinalIgnoreCase) ? "BOOK" : "LEARN_MORE", url);
            p.Status = "Posted";
            p.ExternalId = name;
            p.PostedUrl = postUrl;
            p.PostedAt = now;
            p.PostedByName = actor.Name;
            p.Error = null;
        }
        catch (GoogleApiException ex)
        {
            p!.Status = "Failed";
            p.Error = ex.HttpStatus is 403 or 429
                ? "Google refused: " + ex.Message + " Business Profile posts need Google's approval for the CMS's Google project and a new sign-in in Google → Setup."
                : "Google refused: " + ex.Message;
        }
        p.UpdatedAt = now;
        await DoneIfFinishedAsync(q, now);
        await _db.SaveChangesAsync();
        return p.Status == "Posted"
            ? WorkResult<StudioDetailDto>.Success(await DetailAsync(actor, q), "Posted on Google.")
            : No<StudioDetailDto>(502, p.Error!);
    }

    public async Task<WorkResult<StudioDetailDto>> MarkAsync(StudioActor actor, Guid questionId, string channel, string? url, bool skip)
    {
        var c = StudioRules.ChannelOf(channel);
        if (c == null) return No<StudioDetailDto>(404, "There is no such channel.");
        var now = _now();
        if (skip)
        {
            if (!actor.CanWrite || actor.ViaClaude) return No<StudioDetailDto>(403, "This needs \"Write in Brand Studio\".");
            var q0 = await _db.BrandQuestions.FirstOrDefaultAsync(x => x.QuestionId == questionId);
            if (q0 == null) return No<StudioDetailDto>(404, "This question does not exist.");
            var p0 = await _db.BrandPieces.FirstOrDefaultAsync(r => r.QuestionId == questionId && r.Channel == channel);
            if (p0?.Status is "Posted" or "InCompose") return No<StudioDetailDto>(409, "This is already out.");
            if (p0 == null)
            {
                p0 = new BrandPiece { PieceId = Guid.NewGuid(), QuestionId = questionId, Channel = channel, CreatedAt = now };
                _db.BrandPieces.Add(p0);
            }
            p0.Status = "Skipped";
            p0.UpdatedAt = now;
            await DoneIfFinishedAsync(q0, now);
            await _db.SaveChangesAsync();
            return WorkResult<StudioDetailDto>.Success(await DetailAsync(actor, q0), $"Not posting on {c.Label}.");
        }

        if (c.Way != "copy") return No<StudioDetailDto>(400, $"{c.Label} is sent from here, not marked by hand.");
        var link = (url ?? string.Empty).Trim();
        if (link.Length > 0 && (!Uri.TryCreate(link, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps))
            return No<StudioDetailDto>(400, "Paste the post's link (https://…).");
        if (link.Length > 500) return No<StudioDetailDto>(400, "The link is too long.");
        var (q, p, problem, status) = await ForSendAsync(actor, questionId, channel);
        if (problem != null) return No<StudioDetailDto>(status, problem);
        p!.Status = "Posted";
        p.PostedUrl = link.Length == 0 ? null : link;
        p.PostedAt = now;
        p.PostedByName = actor.Name;
        p.Error = null;
        p.UpdatedAt = now;
        await DoneIfFinishedAsync(q!, now);
        await _db.SaveChangesAsync();
        return WorkResult<StudioDetailDto>.Success(await DetailAsync(actor, q!), $"Marked as posted on {c.Label}.");
    }

    /// <summary>Done once something is out and every written post is out or skipped.</summary>
    private async Task DoneIfFinishedAsync(BrandQuestion q, DateTime now)
    {
        var pieces = await _db.BrandPieces.Where(r => r.QuestionId == q.QuestionId).ToListAsync();
        var local = _db.ChangeTracker.Entries<BrandPiece>().Select(e => e.Entity).Where(r => r.QuestionId == q.QuestionId);
        var all = pieces.Concat(local).DistinctBy(r => r.PieceId).ToList();
        var done = all.Any(r => r.Status is "Posted" or "InCompose") && all.All(r => r.Status is "Posted" or "InCompose" or "Skipped");
        if (done && q.Status == "Approved") { q.Status = "Done"; q.UpdatedAt = now; }
        else if (!done && q.Status == "Done") { q.Status = "Approved"; q.UpdatedAt = now; }
    }

    public async Task<WorkResult<List<StudioPostedItem>>> PostedAsync(string? brand, int take)
    {
        take = Math.Clamp(take, 1, 200);
        var pieces = await _db.BrandPieces.AsNoTracking()
            .Where(p => p.Status == "Posted" || p.Status == "InCompose" || p.Status == "Failed")
            .OrderByDescending(p => p.UpdatedAt).Take(take * 2).ToListAsync();
        var ids = pieces.Select(p => p.QuestionId).Distinct().ToList();
        var questions = await _db.BrandQuestions.AsNoTracking().Where(q => ids.Contains(q.QuestionId)).ToDictionaryAsync(q => q.QuestionId);
        var list = pieces
            .Where(p => questions.ContainsKey(p.QuestionId) && (string.IsNullOrEmpty(brand) || questions[p.QuestionId].Brand == brand))
            .Take(take)
            .Select(p => new StudioPostedItem
            {
                QuestionId = p.QuestionId, Question = questions[p.QuestionId].Question, Brand = questions[p.QuestionId].Brand, Channel = p.Channel,
                Label = StudioRules.ChannelOf(p.Channel)?.Label ?? p.Channel, Status = p.Status, PostedUrl = p.PostedUrl, PostedAt = p.PostedAt ?? p.UpdatedAt,
                PostedBy = p.PostedByName, Error = p.Error,
            }).ToList();
        return WorkResult<List<StudioPostedItem>>.Success(list);
    }

    // ── Question Bank refresh ────────────────────────────────────────────────

    public async Task<int> RefreshAsync(CancellationToken ct)
    {
        var now = _now();
        var since = DateOnly.FromDateTime(now.AddDays(-28));
        var askedSince = now.AddDays(-30);

        // What enquiries said in the last 30 days, held in memory only for counting; nothing of it is kept.
        var links = await _db.BrandChannels.AsNoTracking().ToListAsync(ct);
        string? BrandOf(string channel, string channelRef) => links.FirstOrDefault(l => l.Channel == channel && l.ChannelRef == channelRef)?.Brand;
        var texts = new List<(string? Brand, string Text)>();
        var wa = await _db.WaMessages.AsNoTracking().Where(m => m.Direction == "In" && m.CreatedAt >= askedSince && m.Body != null)
            .Select(m => m.Body!).Take(20000).ToListAsync(ct);
        var waBrand = BrandOf("whatsapp", "marketing");
        texts.AddRange(wa.Select(t => (waBrand, t.ToLowerInvariant())));
        var dms = await (from m in _db.SocialMessages.AsNoTracking()
                         join c in _db.SocialContacts.AsNoTracking() on m.ContactId equals c.ContactId
                         where m.Direction == "In" && m.CreatedAt >= askedSince && m.Text != null
                         select new { c.AccountId, c.Channel, Text = m.Text! }).Take(20000).ToListAsync(ct);
        texts.AddRange(dms.Select(d => (BrandOf(d.Channel == "instagram" ? "instagram" : "facebook", d.AccountId.ToString()) ?? BrandOf("facebook", d.AccountId.ToString()), d.Text.ToLowerInvariant())));
        var comments = await _db.SocialComments.AsNoTracking().Where(c => !c.FromUs && c.CreatedAt >= askedSince && c.Text != null)
            .Select(c => new { c.AccountId, c.Channel, Text = c.Text! }).Take(20000).ToListAsync(ct);
        texts.AddRange(comments.Select(d => (BrandOf(d.Channel, d.AccountId.ToString()) ?? BrandOf("facebook", d.AccountId.ToString()), d.Text.ToLowerInvariant())));

        var changed = 0;
        foreach (var brand in StudioRules.Brands)
        {
            var keywords = await _db.Keywords.AsNoTracking().Where(k => k.Site == brand && k.Status == "active").ToListAsync(ct);
            var questions = keywords.Where(k => StudioRules.IsQuestion(k.Text, k.Intent)).ToList();
            var ids = questions.Select(k => k.KeywordId).ToList();
            var impressions = (await _db.KeywordObservations.AsNoTracking()
                    .Where(o => o.Day >= since && o.Source == "gsc" && ids.Contains(o.KeywordId))
                    .Select(o => new { o.KeywordId, o.Impressions, o.Page }).ToListAsync(ct))
                .GroupBy(o => o.KeywordId)
                .ToDictionary(g => g.Key, g => (Impressions: (long)g.Sum(o => o.Impressions),
                    Page: g.Where(o => o.Page != null).GroupBy(o => o.Page).OrderByDescending(x => x.Sum(o => o.Impressions)).Select(x => x.Key).FirstOrDefault()));
            var topics = await _db.KeywordTopics.AsNoTracking().Where(t => t.Site == brand).ToDictionaryAsync(t => t.TopicId, t => t.TargetPage, ct);
            var mine = texts.Where(t => t.Brand == null || t.Brand == brand).Select(t => t.Text).ToList();
            var bank = await _db.BrandQuestions.Where(q => q.Brand == brand).ToDictionaryAsync(q => q.Normalized, ct);

            foreach (var k in questions)
            {
                var norm = StudioRules.Normalize(k.Text);
                if (norm.Length > 300) continue;
                var hasGsc = impressions.TryGetValue(k.KeywordId, out var gsc);
                long? searches = k.AvgMonthlySearches ?? (hasGsc ? gsc.Impressions : null);
                var words = StudioRules.MatchWords(norm);
                var asked = mine.Count(t => StudioRules.Matches(words, t));
                var linkPath = (k.TopicId is { } tid && topics.TryGetValue(tid, out var target) && !string.IsNullOrWhiteSpace(target) ? target : null) ?? (hasGsc ? gsc.Page : null);
                var score = StudioRules.Score(searches, asked);
                var source = string.Join(",", new[] { "search", asked > 0 ? "enquiries" : null }.Where(s => s != null));

                if (bank.TryGetValue(norm, out var row))
                {
                    if (row.Searches == searches && row.Asked == asked && row.Score == score && row.LinkPath == (linkPath ?? row.LinkPath) && row.TopicId == k.TopicId) continue;
                    row.Searches = searches;
                    row.Asked = asked;
                    row.Score = score;
                    row.LinkPath = linkPath ?? row.LinkPath;
                    row.TopicId = k.TopicId;
                    row.KeywordId ??= k.KeywordId;
                    if (!row.Sources.Contains("search")) row.Sources = string.Join(",", Split(row.Sources).Append("search").Distinct());
                    if (asked > 0 && !row.Sources.Contains("enquiries")) row.Sources = string.Join(",", Split(row.Sources).Append("enquiries").Distinct());
                    row.UpdatedAt = now;
                }
                else
                {
                    row = new BrandQuestion
                    {
                        QuestionId = Guid.NewGuid(), Brand = brand, Question = StudioRules.Display(k.Text), Normalized = norm, Language = k.Language,
                        IsHealth = StudioRules.IsHealth(brand, k.Text), TopicId = k.TopicId, KeywordId = k.KeywordId, Sources = source, Searches = searches,
                        Asked = asked, Score = score, LinkPath = linkPath, Status = "New", CreatedAt = now, UpdatedAt = now,
                    };
                    _db.BrandQuestions.Add(row);
                    bank[norm] = row;
                }
                changed++;
            }

            // Searches taken in before the stricter rule (names like "Atif akram"): set aside, with the reason, if nobody worked on them.
            foreach (var row in bank.Values.Where(r => r.KeywordId != null && r.Kind == "question" && r.Status == "New" && r.Asked == 0
                                                       && !StudioRules.IsQuestion(r.Question.TrimEnd('?'), keywords.FirstOrDefault(k => k.KeywordId == r.KeywordId)?.Intent)))
            {
                row.Status = "Skipped";
                row.SkipReason = "Not a question: a name or a short search (set aside by the CMS).";
                row.UpdatedAt = now;
                changed++;
            }

            // Questions the team added: keep the enquiry count fresh too.
            foreach (var row in bank.Values.Where(r => r.KeywordId == null && r.Kind == "question"))
            {
                var asked = mine.Count(t => StudioRules.Matches(StudioRules.MatchWords(row.Normalized), t));
                if (asked == row.Asked) continue;
                row.Asked = asked;
                row.Score = StudioRules.Score(row.Searches, asked);
                row.UpdatedAt = now;
                changed++;
            }
            await _db.SaveChangesAsync(ct);
        }
        return changed;
    }
}
