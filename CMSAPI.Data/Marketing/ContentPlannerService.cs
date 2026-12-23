using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using CMSAPI.Application.Services;
using CMSAPI.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using R = CMSAPI.Application.Models.ContentPlannerRules;

namespace CMSAPI.Data.Marketing;

/// <summary>
/// Marketing → Content Planner (script 58). A piece is a content-plan record (KeywordContent) with its pillar, series,
/// voice and week; ContentChannels say where and when it goes out (UTC, shown in India time); ContentSlots are the
/// playbook's weekly rhythm, so a day with no piece on a platform shows the empty slot. Nothing is posted from here:
/// direct platforms go out through Social and Google, the others are posted by a person who pastes the link back.
/// </summary>
public class ContentPlannerService : IContentPlannerService
{
    private readonly CmsDbContext _db;
    private readonly Func<DateTime> _now;

    public ContentPlannerService(CmsDbContext db) : this(db, () => DateTime.UtcNow) { }

    internal ContentPlannerService(CmsDbContext db, Func<DateTime> now)
    {
        _db = db;
        _now = now;
    }

    private static WorkResult<T> Fail<T>(int status, string message) => WorkResult<T>.Fail(status, message);
    private static WorkResult<T> NoEdit<T>() => WorkResult<T>.Fail(403, "Your role can look at the plan but not change it.");

    // ── The week ────────────────────────────────────────────────────────────────────────────────

    public async Task<PlannerWeekDto> WeekAsync(DateOnly day, string? voice, string? pillar, CancellationToken ct = default)
    {
        var start = R.WeekStartOf(day);
        var from = R.ToUtc(start, TimeOnly.MinValue);
        var to = R.ToUtc(start.AddDays(7), TimeOnly.MinValue);

        var channels = await _db.ContentChannels.AsNoTracking().Where(c => c.ScheduledAt >= from && c.ScheduledAt < to).ToListAsync(ct);
        var ids = channels.Select(c => c.ContentId).Distinct().ToList();
        var pieces = await _db.KeywordContent.AsNoTracking().Where(p => ids.Contains(p.ContentId) || p.WeekStart == start).ToListAsync(ct);
        var pieceIds = pieces.Select(p => p.ContentId).ToList();
        var allChannels = await _db.ContentChannels.AsNoTracking().Where(c => pieceIds.Contains(c.ContentId)).ToListAsync(ct);
        var series = await _db.ContentSeries.AsNoTracking().ToDictionaryAsync(s => s.SeriesId, s => s.Name, ct);
        var slots = await _db.ContentSlots.AsNoTracking().Where(s => s.IsActive).OrderBy(s => s.DayOfWeek).ThenBy(s => s.Time).ThenBy(s => s.SortOrder).ToListAsync(ct);
        var week = await _db.ContentWeeks.AsNoTracking().FirstOrDefaultAsync(w => w.WeekStart == start, ct);

        var byId = pieces.ToDictionary(p => p.ContentId);
        bool Shown(KeywordContent p) => (voice == null || p.Voice == voice) && (pillar == null || p.Pillar == pillar);

        var dto = new PlannerWeekDto
        {
            WeekStart = start,
            Theme = week?.Theme,
            RecordingAt = week?.RecordingAt == null ? null : R.IndiaText(week.RecordingAt.Value),
            RecordingNote = week?.RecordingNote,
            Days = Enumerable.Range(0, 7).Select(start.AddDays).ToList(),
        };

        var filledSlots = 0;
        foreach (var (key, label, _) in R.Platforms)
        {
            var row = new PlannerRowDto { Platform = key, Label = label };
            foreach (var d in dto.Days)
            {
                var onDay = channels.Where(c => c.Platform == key && R.IndiaDay(c.ScheduledAt!.Value) == d).OrderBy(c => c.ScheduledAt).ToList();
                var daySlots = slots.Where(s => s.Platform == key && s.DayOfWeek == R.IsoDay(d)).ToList();
                var cell = new PlannerCellDto { Day = d };
                foreach (var c in onDay)
                {
                    if (!byId.TryGetValue(c.ContentId, out var p) || !Shown(p)) continue;
                    var local = R.IndiaNow(c.ScheduledAt!.Value);
                    var slot = daySlots.OrderBy(s => Math.Abs((s.Time.ToTimeSpan() - local.TimeOfDay).TotalMinutes)).FirstOrDefault();
                    cell.Pieces.Add(Card(p, c, slot?.Format, series));
                }
                // A slot is filled by any piece on that platform that day, whatever the filters show.
                if (onDay.Count > 0) filledSlots += daySlots.Count;
                else cell.EmptySlots.AddRange(daySlots.Where(s => voice == null || s.Voice == null || s.Voice == voice)
                    .Select(s => new PlannerSlotDto { SlotId = s.SlotId, Time = s.Time.ToString("HH:mm"), Format = s.Format, Voice = s.Voice }));
                row.Cells.Add(cell);
            }
            dto.Rows.Add(row);
        }

        var scheduledIds = allChannels.Where(c => c.ScheduledAt != null).Select(c => c.ContentId).ToHashSet();
        dto.Unscheduled = pieces.Where(p => p.WeekStart == start && !scheduledIds.Contains(p.ContentId) && Shown(p))
            .OrderBy(p => p.Title).Select(p => Card(p, null, null, series)).ToList();
        dto.Slots = slots.Count;
        dto.SlotsFilled = filledSlots;
        dto.Review = pieces.Count(p => p.Stage == "review" || allChannels.Any(c => c.ContentId == p.ContentId && c.Status == "review"));
        dto.Scheduled = channels.Count(c => c.Status == "scheduled");
        dto.ByHandDue = channels.Count(c => c.Mode == "hand" && c.Status != "posted" && c.Status != "skipped");
        return dto;
    }

    private static PlannerCardDto Card(KeywordContent p, ContentChannel? c, string? format, Dictionary<Guid, string> series) => new()
    {
        ContentId = p.ContentId,
        ChannelId = c?.ChannelId,
        Title = p.Title,
        Pillar = p.Pillar,
        Voice = p.Voice,
        Series = p.SeriesId.HasValue && series.TryGetValue(p.SeriesId.Value, out var s) ? s : null,
        Time = c?.ScheduledAt == null ? null : R.IndiaNow(c.ScheduledAt.Value).ToString("HH:mm"),
        Format = format,
        Stage = p.Stage,
        Status = c?.Status,
        Mode = c?.Mode,
    };

    public async Task<WorkResult<PlannerWeekDto>> SaveWeekAsync(ContentActor actor, DateOnly weekStart, PlannerWeekSave save, CancellationToken ct = default)
    {
        if (!actor.CanEdit) return NoEdit<PlannerWeekDto>();
        var start = R.WeekStartOf(weekStart);
        var theme = Clean(save.Theme);
        var note = Clean(save.RecordingNote);
        if (theme?.Length > R.MaxTheme) return Fail<PlannerWeekDto>(400, $"The theme can be up to {R.MaxTheme} characters.");
        if (note?.Length > R.MaxNote) return Fail<PlannerWeekDto>(400, $"The recording note can be up to {R.MaxNote} characters.");
        DateTime? at;
        try { at = R.ParseIndia(save.RecordingAt); }
        catch (FormatException e) { return Fail<PlannerWeekDto>(400, e.Message); }

        var week = await _db.ContentWeeks.FirstOrDefaultAsync(w => w.WeekStart == start, ct);
        if (week == null) { week = new ContentWeek { WeekStart = start }; _db.ContentWeeks.Add(week); }
        week.Theme = theme;
        week.RecordingAt = at;
        week.RecordingNote = note;
        week.UpdatedByUserId = actor.UserId;
        week.UpdatedAt = _now();
        await _db.SaveChangesAsync(ct);
        return WorkResult<PlannerWeekDto>.Success(await WeekAsync(start, null, null, ct), "Week saved.");
    }

    // ── One piece ───────────────────────────────────────────────────────────────────────────────

    public async Task<WorkResult<PlannerPieceDto>> PieceAsync(Guid contentId, CancellationToken ct = default)
    {
        var p = await _db.KeywordContent.AsNoTracking().FirstOrDefaultAsync(x => x.ContentId == contentId, ct);
        if (p == null) return Fail<PlannerPieceDto>(404, "That piece is not in the plan.");
        var channels = await _db.ContentChannels.AsNoTracking().Where(c => c.ContentId == contentId).ToListAsync(ct);
        string? seriesName = null;
        if (p.SeriesId.HasValue) seriesName = await _db.ContentSeries.AsNoTracking().Where(s => s.SeriesId == p.SeriesId).Select(s => s.Name).FirstOrDefaultAsync(ct);
        return WorkResult<PlannerPieceDto>.Success(new PlannerPieceDto
        {
            ContentId = p.ContentId, Site = p.Site, Kind = p.Kind, Title = p.Title, Stage = p.Stage, Pillar = p.Pillar,
            SeriesId = p.SeriesId, SeriesName = seriesName, Voice = p.Voice, WeekStart = p.WeekStart, MainText = p.MainText,
            RecordingNote = p.RecordingNote, OwnerUserId = p.OwnerUserId, DueDate = p.DueDate, Url = p.Url,
            CreatedAt = p.CreatedAt, UpdatedAt = p.UpdatedAt,
            Channels = channels
                .OrderBy(c => Array.FindIndex(R.Platforms, x => x.Key == c.Platform))
                .Select(c => new PlannerChannelDto
                {
                    ChannelId = c.ChannelId, Platform = c.Platform, Label = R.PlatformLabel(c.Platform),
                    When = c.ScheduledAt == null ? null : R.IndiaText(c.ScheduledAt.Value),
                    Mode = c.Mode, Status = c.Status, PostUrl = c.PostUrl, PostedAt = c.PostedAt,
                }).ToList(),
        });
    }

    public async Task<WorkResult<PlannerPieceDto>> SavePieceAsync(ContentActor actor, Guid? contentId, PlannerPieceSave save, CancellationToken ct = default)
    {
        if (!actor.CanEdit) return NoEdit<PlannerPieceDto>();
        var title = Clean(save.Title);
        if (string.IsNullOrEmpty(title)) return Fail<PlannerPieceDto>(400, "Give the piece a title.");
        if (title.Length > R.MaxTitle) return Fail<PlannerPieceDto>(400, $"The title can be up to {R.MaxTitle} characters.");
        var site = save.Site?.Trim().ToLowerInvariant();
        if (site != null && site != "nexeagle" && site != "doctordekho") return Fail<PlannerPieceDto>(400, "Site is nexeagle or doctordekho.");
        var kind = save.Kind?.Trim().ToLowerInvariant();
        if (kind != null && !KeywordKinds.ContentKinds.Contains(kind)) return Fail<PlannerPieceDto>(400, "Kind is one of " + string.Join(", ", KeywordKinds.ContentKinds) + ".");
        var stage = save.Stage?.Trim().ToLowerInvariant();
        if (stage != null && !KeywordKinds.Stages.Contains(stage)) return Fail<PlannerPieceDto>(400, "Stage is one of " + string.Join(", ", KeywordKinds.Stages) + ".");
        var pillar = Clean(save.Pillar)?.ToLowerInvariant();
        if (pillar != null && !R.IsPillar(pillar)) return Fail<PlannerPieceDto>(400, "Pillar is one of " + string.Join(", ", R.Pillars.Select(p => p.Key)) + ".");
        var voice = Clean(save.Voice)?.ToLowerInvariant();
        if (voice != null && !R.Voices.Contains(voice)) return Fail<PlannerPieceDto>(400, "Voice is one of " + string.Join(", ", R.Voices) + ".");
        var mainText = save.MainText?.Trim();
        if (mainText?.Length > R.MaxMainText) return Fail<PlannerPieceDto>(400, $"The main text can be up to {R.MaxMainText:N0} characters.");
        var recording = Clean(save.RecordingNote);
        if (recording?.Length > R.MaxNote) return Fail<PlannerPieceDto>(400, $"The recording note can be up to {R.MaxNote} characters.");
        if (save.SeriesId.HasValue && !await _db.ContentSeries.AnyAsync(s => s.SeriesId == save.SeriesId, ct))
            return Fail<PlannerPieceDto>(404, "That series is not in the planner.");

        var wanted = new List<(string Platform, DateTime? At, string Mode, string Status)>();
        foreach (var c in save.Channels ?? new List<PlannerChannelSave>())
        {
            var platform = c.Platform?.Trim().ToLowerInvariant() ?? string.Empty;
            if (!R.IsPlatform(platform)) return Fail<PlannerPieceDto>(400, $"\"{c.Platform}\" is not a platform here. Use one of " + string.Join(", ", R.Platforms.Select(p => p.Key)) + ".");
            if (wanted.Any(w => w.Platform == platform)) return Fail<PlannerPieceDto>(400, $"{R.PlatformLabel(platform)} is listed twice.");
            DateTime? at;
            try { at = R.ParseIndia(c.When); }
            catch (FormatException e) { return Fail<PlannerPieceDto>(400, e.Message); }
            var mode = c.Mode?.Trim().ToLowerInvariant() ?? R.DefaultMode(platform);
            if (!R.Modes.Contains(mode)) return Fail<PlannerPieceDto>(400, "Mode is direct or hand.");
            var status = c.Status?.Trim().ToLowerInvariant() ?? (at == null ? "draft" : "draft");
            if (!R.ChannelStatuses.Contains(status)) return Fail<PlannerPieceDto>(400, "A platform's status is one of " + string.Join(", ", R.ChannelStatuses) + ".");
            if (status == "posted") return Fail<PlannerPieceDto>(400, "A platform is marked posted with its post's link, not here.");
            wanted.Add((platform, at, mode, status));
        }

        // The playbook's guardrails stop approval: a partner named without consent, patient details, promises.
        if (wanted.Any(w => w.Status is "approved" or "scheduled"))
        {
            var checks = ContentGuardrails.Check(title + "\n" + mainText, await ContentOpsService.ConsentListAsync(_db, ct), R.IndiaDay(_now()), recording);
            if (!checks.Ok) return Fail<PlannerPieceDto>(400, "Not approved: " + checks.Must[0]);
        }

        var now = _now();
        KeywordContent? p;
        if (contentId.HasValue)
        {
            p = await _db.KeywordContent.FirstOrDefaultAsync(x => x.ContentId == contentId, ct);
            if (p == null) return Fail<PlannerPieceDto>(404, "That piece is not in the plan.");
        }
        else
        {
            p = new KeywordContent { ContentId = Guid.NewGuid(), Site = site ?? "nexeagle", Kind = kind ?? "social", Stage = stage ?? "idea", Languages = "en", CreatedByUserId = actor.UserId, CreatedAt = now };
            _db.KeywordContent.Add(p);
        }
        p.Title = title;
        if (site != null) p.Site = site;
        if (kind != null) p.Kind = kind;
        if (stage != null)
        {
            if (stage == "published" && p.PublishedAt == null) p.PublishedAt = now;
            p.Stage = stage;
        }
        p.Pillar = pillar;
        p.SeriesId = save.SeriesId;
        p.Voice = voice;
        p.MainText = string.IsNullOrEmpty(mainText) ? null : mainText;
        p.RecordingNote = recording;
        p.OwnerUserId = save.OwnerUserId ?? p.OwnerUserId;
        p.DueDate = save.DueDate ?? p.DueDate;
        var firstAt = wanted.Where(w => w.At != null).Select(w => w.At!.Value).DefaultIfEmpty().Min();
        p.WeekStart = save.WeekStart.HasValue ? R.WeekStartOf(save.WeekStart.Value)
            : firstAt != default ? R.WeekStartOf(R.IndiaDay(firstAt)) : p.WeekStart;
        p.UpdatedByUserId = actor.UserId;
        p.UpdatedAt = now;

        if (save.Channels != null)
        {
            var have = await _db.ContentChannels.Where(c => c.ContentId == p.ContentId).ToListAsync(ct);
            foreach (var old in have.Where(h => wanted.All(w => w.Platform != h.Platform)))
            {
                if (old.Status == "posted") return Fail<PlannerPieceDto>(400, $"{R.PlatformLabel(old.Platform)} is already posted and stays on the piece.");
                _db.ContentChannels.Remove(old);
            }
            foreach (var w in wanted)
            {
                var c = have.FirstOrDefault(h => h.Platform == w.Platform);
                if (c == null) { c = new ContentChannel { ChannelId = Guid.NewGuid(), ContentId = p.ContentId, Platform = w.Platform }; _db.ContentChannels.Add(c); }
                else if (c.Status == "posted") continue;
                c.ScheduledAt = w.At;
                c.Mode = w.Mode;
                c.Status = w.Status;
                c.UpdatedAt = now;
            }
        }

        await _db.SaveChangesAsync(ct);
        var result = await PieceAsync(p.ContentId, ct);
        return result.Ok ? WorkResult<PlannerPieceDto>.Success(result.Data!, contentId.HasValue ? "Saved." : "Added to the plan.") : result;
    }

    public async Task<WorkResult<PlannerPieceDto>> MarkPostedAsync(ContentActor actor, Guid channelId, string url, CancellationToken ct = default)
    {
        if (!actor.CanEdit) return NoEdit<PlannerPieceDto>();
        var link = url?.Trim() ?? string.Empty;
        if (!Uri.TryCreate(link, UriKind.Absolute, out var u) || (u.Scheme != Uri.UriSchemeHttps && u.Scheme != Uri.UriSchemeHttp) || link.Length > 500)
            return Fail<PlannerPieceDto>(400, "Paste the post's full link, starting with https://.");
        var c = await _db.ContentChannels.FirstOrDefaultAsync(x => x.ChannelId == channelId, ct);
        if (c == null) return Fail<PlannerPieceDto>(404, "That platform is not on any piece.");
        var now = _now();
        c.Status = "posted";
        c.PostUrl = link;
        c.PostedAt = now;
        c.PostedByUserId = actor.UserId;
        c.UpdatedAt = now;

        var p = await _db.KeywordContent.FirstAsync(x => x.ContentId == c.ContentId, ct);
        var others = await _db.ContentChannels.Where(x => x.ContentId == c.ContentId && x.ChannelId != channelId).ToListAsync(ct);
        if (others.All(o => o.Status is "posted" or "skipped"))
        {
            p.Stage = "published";
            p.PublishedAt ??= now;
        }
        p.Url ??= link;
        p.UpdatedByUserId = actor.UserId;
        p.UpdatedAt = now;
        await _db.SaveChangesAsync(ct);
        var result = await PieceAsync(p.ContentId, ct);
        return result.Ok ? WorkResult<PlannerPieceDto>.Success(result.Data!, "Marked posted.") : result;
    }

    // ── The pillar mix ──────────────────────────────────────────────────────────────────────────

    public async Task<PlannerMixDto> MixAsync(int year, int month, CancellationToken ct = default)
    {
        var first = new DateOnly(year, month, 1);
        var next = first.AddMonths(1);
        var from = R.ToUtc(first, TimeOnly.MinValue);
        var to = R.ToUtc(next, TimeOnly.MinValue);

        var channels = await _db.ContentChannels.AsNoTracking().Where(c => c.ScheduledAt >= from && c.ScheduledAt < to).ToListAsync(ct);
        var ids = channels.Select(c => c.ContentId).Distinct().ToList();
        var pieces = await _db.KeywordContent.AsNoTracking()
            .Where(p => ids.Contains(p.ContentId) || (p.WeekStart >= first && p.WeekStart < next) || (p.DueDate >= first && p.DueDate < next))
            .ToListAsync(ct);
        var pieceIds = pieces.Select(p => p.ContentId).ToList();
        var pieceChannels = await _db.ContentChannels.AsNoTracking().Where(c => pieceIds.Contains(c.ContentId)).ToListAsync(ct);
        var slots = await _db.ContentSlots.AsNoTracking().Where(s => s.IsActive).ToListAsync(ct);
        var series = await _db.ContentSeries.AsNoTracking().Where(s => s.IsActive).OrderBy(s => s.SortOrder).ThenBy(s => s.Name).ToListAsync(ct);

        var withPillar = pieces.Where(p => p.Pillar != null).ToList();
        var dto = new PlannerMixDto
        {
            Month = first.ToString("yyyy-MM"),
            Pieces = pieces.Count,
            WithoutPillar = pieces.Count - withPillar.Count,
            ByFounder = pieces.Count(p => p.Voice == "founder"),
            ByHandWaiting = channels.Count(c => c.Mode == "hand" && c.Status != "posted" && c.Status != "skipped" && c.ScheduledAt <= _now()),
        };
        foreach (var (key, name, target) in R.Pillars)
        {
            var count = withPillar.Count(p => p.Pillar == key);
            dto.Pillars.Add(new PlannerPillarDto
            {
                Key = key, Name = name, Count = count, Target = target,
                Share = withPillar.Count == 0 ? 0 : (int)Math.Round(count * 100.0 / withPillar.Count),
            });
        }
        dto.Series = series.Select(s => new PlannerSeriesDto
        {
            SeriesId = s.SeriesId, Name = s.Name, Pillar = s.Pillar, Platforms = s.Platforms, Rhythm = s.Rhythm, IsActive = s.IsActive,
            Planned = pieces.Count(p => p.SeriesId == s.SeriesId),
            Posted = pieces.Count(p => p.SeriesId == s.SeriesId && pieceChannels.Any(c => c.ContentId == p.ContentId && c.Status == "posted")),
        }).ToList();

        for (var d = first; d < next; d = d.AddDays(1))
        {
            foreach (var s in slots.Where(s => s.DayOfWeek == R.IsoDay(d)))
            {
                dto.SlotsInMonth++;
                if (channels.Any(c => c.Platform == s.Platform && R.IndiaDay(c.ScheduledAt!.Value) == d)) dto.SlotsFilled++;
            }
        }
        return dto;
    }

    // ── Series and slots ────────────────────────────────────────────────────────────────────────

    public async Task<List<PlannerSeriesDto>> SeriesAsync(CancellationToken ct = default)
    {
        var series = await _db.ContentSeries.AsNoTracking().OrderBy(s => s.SortOrder).ThenBy(s => s.Name).ToListAsync(ct);
        var counts = await _db.KeywordContent.AsNoTracking().Where(p => p.SeriesId != null)
            .GroupBy(p => p.SeriesId).Select(g => new { Id = g.Key, N = g.Count() }).ToListAsync(ct);
        return series.Select(s => new PlannerSeriesDto
        {
            SeriesId = s.SeriesId, Name = s.Name, Pillar = s.Pillar, Platforms = s.Platforms, Rhythm = s.Rhythm, IsActive = s.IsActive,
            Planned = counts.FirstOrDefault(c => c.Id == s.SeriesId)?.N ?? 0,
        }).ToList();
    }

    public async Task<WorkResult<PlannerSeriesDto>> SaveSeriesAsync(ContentActor actor, Guid? seriesId, PlannerSeriesSave save, CancellationToken ct = default)
    {
        if (!actor.CanEdit) return NoEdit<PlannerSeriesDto>();
        var name = Clean(save.Name);
        if (string.IsNullOrEmpty(name) || name.Length > 120) return Fail<PlannerSeriesDto>(400, "Give the series a name of up to 120 characters.");
        var pillar = Clean(save.Pillar)?.ToLowerInvariant();
        if (pillar != null && !R.IsPillar(pillar)) return Fail<PlannerSeriesDto>(400, "Pillar is one of " + string.Join(", ", R.Pillars.Select(p => p.Key)) + ".");
        var platforms = Clean(save.Platforms);
        var rhythm = Clean(save.Rhythm);
        if (platforms?.Length > 300 || rhythm?.Length > 60) return Fail<PlannerSeriesDto>(400, "Platforms can be up to 300 characters and the rhythm up to 60.");
        if (await _db.ContentSeries.AnyAsync(s => s.Name == name && s.SeriesId != seriesId, ct)) return Fail<PlannerSeriesDto>(409, "A series of that name is already there.");

        var now = _now();
        ContentSeries? s;
        if (seriesId.HasValue)
        {
            s = await _db.ContentSeries.FirstOrDefaultAsync(x => x.SeriesId == seriesId, ct);
            if (s == null) return Fail<PlannerSeriesDto>(404, "That series is not in the planner.");
        }
        else
        {
            s = new ContentSeries { SeriesId = Guid.NewGuid(), CreatedAt = now, SortOrder = await _db.ContentSeries.CountAsync(ct) + 1 };
            _db.ContentSeries.Add(s);
        }
        s.Name = name;
        s.Pillar = pillar;
        s.Platforms = platforms;
        s.Rhythm = rhythm;
        s.IsActive = save.IsActive;
        s.UpdatedAt = now;
        await _db.SaveChangesAsync(ct);
        return WorkResult<PlannerSeriesDto>.Success(new PlannerSeriesDto { SeriesId = s.SeriesId, Name = s.Name, Pillar = s.Pillar, Platforms = s.Platforms, Rhythm = s.Rhythm, IsActive = s.IsActive }, "Series saved.");
    }

    public async Task<List<PlannerSlotDtoFull>> SlotsAsync(CancellationToken ct = default) =>
        (await _db.ContentSlots.AsNoTracking().OrderBy(s => s.DayOfWeek).ThenBy(s => s.Time).ThenBy(s => s.SortOrder).ToListAsync(ct))
        .Select(SlotDto).ToList();

    private static PlannerSlotDtoFull SlotDto(ContentSlot s) => new()
    {
        SlotId = s.SlotId, DayOfWeek = s.DayOfWeek, Time = s.Time.ToString("HH:mm"), Platform = s.Platform, Format = s.Format, Voice = s.Voice, IsActive = s.IsActive,
    };

    public async Task<WorkResult<PlannerSlotDtoFull>> SaveSlotAsync(ContentActor actor, Guid? slotId, PlannerSlotSave save, CancellationToken ct = default)
    {
        if (!actor.CanEdit) return NoEdit<PlannerSlotDtoFull>();
        if (save.DayOfWeek < 1 || save.DayOfWeek > 7) return Fail<PlannerSlotDtoFull>(400, "Day is 1 (Monday) to 7 (Sunday).");
        if (!TimeOnly.TryParseExact(save.Time?.Trim(), "HH:mm", out var time)) return Fail<PlannerSlotDtoFull>(400, "Time is HH:mm in India time, e.g. 10:30.");
        var platform = save.Platform?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!R.IsPlatform(platform)) return Fail<PlannerSlotDtoFull>(400, "That is not a platform here.");
        var format = Clean(save.Format);
        if (string.IsNullOrEmpty(format) || format.Length > 60) return Fail<PlannerSlotDtoFull>(400, "Say what goes in the slot (a Reel, a story post…), up to 60 characters.");
        var voice = Clean(save.Voice)?.ToLowerInvariant();
        if (voice != null && !R.Voices.Contains(voice)) return Fail<PlannerSlotDtoFull>(400, "Voice is one of " + string.Join(", ", R.Voices) + ".");

        ContentSlot? s;
        if (slotId.HasValue)
        {
            s = await _db.ContentSlots.FirstOrDefaultAsync(x => x.SlotId == slotId, ct);
            if (s == null) return Fail<PlannerSlotDtoFull>(404, "That slot is not in the rhythm.");
        }
        else
        {
            s = new ContentSlot { SlotId = Guid.NewGuid(), SortOrder = await _db.ContentSlots.CountAsync(ct) + 1 };
            _db.ContentSlots.Add(s);
        }
        s.DayOfWeek = save.DayOfWeek;
        s.Time = time;
        s.Platform = platform;
        s.Format = format;
        s.Voice = voice;
        s.IsActive = save.IsActive;
        s.UpdatedAt = _now();
        await _db.SaveChangesAsync(ct);
        return WorkResult<PlannerSlotDtoFull>.Success(SlotDto(s), "Slot saved.");
    }

    private static string? Clean(string? s)
    {
        var t = s?.Trim();
        return string.IsNullOrEmpty(t) ? null : t;
    }
}
