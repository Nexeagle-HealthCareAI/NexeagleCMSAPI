using System.Collections.Concurrent;
using System.Text.Json;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using CMSAPI.Application.Services;
using CMSAPI.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace CMSAPI.Data.Website;

/// <summary>
/// Careers on nexeagle.com (script 56). Rules in CareerRules. Jobs are written in the CMS and read by the site;
/// applications come from the site's form, with the résumé and letter kept in the CMS file store (never public)
/// under careers/{applicationId}/. Only people with careers.applications see applications or their files.
/// </summary>
public class CareersService : ICareersService
{
    public const string GeneralSlug = "general";
    private const string SiteBase = "https://nexeagle.com";

    private static readonly ConcurrentDictionary<string, Queue<DateTime>> Recent = new();

    private readonly CmsDbContext _db;
    private readonly IDocFileStore _files;
    private readonly IEmailService _email;
    private readonly IConfiguration _config;
    private readonly ILogger<CareersService> _logger;
    private readonly Func<DateTime> _now;

    public CareersService(CmsDbContext db, IDocFileStore files, IEmailService email, IConfiguration config, ILogger<CareersService> logger)
        : this(db, files, email, config, logger, () => DateTime.UtcNow) { }

    internal CareersService(CmsDbContext db, IDocFileStore files, IEmailService email, IConfiguration config, ILogger<CareersService> logger, Func<DateTime> now)
    {
        _db = db;
        _files = files;
        _email = email;
        _config = config;
        _logger = logger;
        _now = now;
    }

    private DateOnly Today => CareerRules.IndiaToday(_now());

    // ── Jobs ────────────────────────────────────────────────────────────────

    public async Task<CareerJobsDto> JobsAsync(CancellationToken ct = default)
    {
        var jobs = await _db.CareerJobs.AsNoTracking().ToListAsync(ct);
        var counts = await _db.CareerApplications.AsNoTracking()
            .GroupBy(a => a.JobId)
            .Select(g => new { JobId = g.Key, All = g.Count(), New = g.Count(a => a.SeenAt == null) })
            .ToListAsync(ct);
        var monthStart = new DateTime(_now().Year, _now().Month, 1, 0, 0, 0, DateTimeKind.Utc);
        var today = Today;

        var dtos = jobs
            .OrderBy(j => j.Status == "Open" ? 0 : j.Status == "Draft" ? 1 : 2)
            .ThenBy(j => j.SortOrder).ThenByDescending(j => j.UpdatedAt)
            .Select(j =>
            {
                var d = Dto(j, today);
                var c = counts.FirstOrDefault(x => x.JobId == j.JobId);
                d.Applications = c?.All ?? 0;
                d.NewApplications = c?.New ?? 0;
                return d;
            }).ToList();

        return new CareerJobsDto
        {
            Jobs = dtos,
            OpenOnSite = jobs.Count(j => CareerRules.OnSite(j.Status, j.ClosesOn, today)),
            Drafts = jobs.Count(j => j.Status == "Draft"),
            ApplicationsThisMonth = await _db.CareerApplications.CountAsync(a => a.ReceivedAt >= monthStart, ct),
            WaitingForFirstLook = counts.Sum(c => c.New),
            GeneralApplications = counts.FirstOrDefault(c => c.JobId == null)?.All ?? 0,
            FilesConfigured = _files.IsConfigured,
        };
    }

    public async Task<WorkResult<CareerJobDto>> JobAsync(Guid jobId, CancellationToken ct = default)
    {
        var j = await _db.CareerJobs.AsNoTracking().FirstOrDefaultAsync(x => x.JobId == jobId, ct);
        if (j == null) return WorkResult<CareerJobDto>.Fail(404, "That job was not found.");
        var d = Dto(j, Today);
        d.Applications = await _db.CareerApplications.CountAsync(a => a.JobId == jobId, ct);
        d.NewApplications = await _db.CareerApplications.CountAsync(a => a.JobId == jobId && a.SeenAt == null, ct);
        return WorkResult<CareerJobDto>.Success(d);
    }

    public async Task<WorkResult<CareerJobDto>> SaveJobAsync(CareersActor actor, Guid? jobId, CareerJobSave s, CancellationToken ct = default)
    {
        if (!actor.CanEdit) return WorkResult<CareerJobDto>.Fail(403, "Needs the website.edit permission.");
        var error = CareerRules.CheckJob(s);
        if (error != null) return WorkResult<CareerJobDto>.Fail(400, error);

        CareerJob? j;
        if (jobId == null)
        {
            j = new CareerJob { JobId = Guid.NewGuid(), Status = "Draft", CreatedByName = actor.Name, CreatedAt = _now() };
            _db.CareerJobs.Add(j);
        }
        else
        {
            j = await _db.CareerJobs.FirstOrDefaultAsync(x => x.JobId == jobId, ct);
            if (j == null) return WorkResult<CareerJobDto>.Fail(404, "That job was not found.");
        }

        var slug = CareerRules.Slug(string.IsNullOrWhiteSpace(s.Slug) ? s.Title : s.Slug);
        if (slug == GeneralSlug) return WorkResult<CareerJobDto>.Fail(400, "\"general\" is kept for applications without a job; choose another web address.");
        if (j.PublishedAt != null && j.Slug != slug && !string.IsNullOrEmpty(j.Slug))
            return WorkResult<CareerJobDto>.Fail(400, "This job has been on the site, so its web address stays as it is: links and Google point to it.");
        if (await _db.CareerJobs.AnyAsync(x => x.Slug == slug && x.JobId != j.JobId, ct))
            return WorkResult<CareerJobDto>.Fail(409, $"Another job already uses nexeagle.com/careers/{slug}. Change the title or the web address.");

        CareerRules.CheckEmails(s.NotifyEmails, out var notify);
        j.Slug = slug;
        j.Title = CareerRules.T(s.Title, 150)!;
        j.Team = CareerRules.T(s.Team, 80);
        j.JobType = s.JobType ?? j.JobType;
        j.Location = CareerRules.T(s.Location, 120);
        j.WorkMode = s.WorkMode ?? j.WorkMode;
        j.Experience = CareerRules.T(s.Experience, 80);
        j.Pay = CareerRules.T(s.Pay, 120);
        j.StartsText = CareerRules.T(s.StartsText, 120);
        j.Summary = CareerRules.T(s.Summary, 400)!;
        j.Duties = CareerRules.Lines(s.Duties, 4000);
        j.Requirements = CareerRules.Lines(s.Requirements, 4000);
        j.NiceToHave = CareerRules.Lines(s.NiceToHave, 2000);
        j.Skills = CareerRules.T(string.Join(", ", CareerRules.Tags(s.Skills)), 400);
        j.ClosesOn = s.ClosesOn;
        j.AsksJson = CareerRules.WriteAsks(s.Asks ?? CareerRules.Asks(j.AsksJson));
        j.QuestionsJson = CareerRules.WriteQuestions(CareerRules.CleanQuestions(s.Questions));
        j.NotifyEmails = notify;
        j.SortOrder = s.SortOrder ?? j.SortOrder;
        j.UpdatedByName = actor.Name;
        j.UpdatedAt = _now();
        await _db.SaveChangesAsync(ct);
        return await JobAsync(j.JobId, ct) is { Ok: true } r ? WorkResult<CareerJobDto>.Success(r.Data!, j.Status == "Open" ? "Saved. The site shows the change within a few minutes." : "Saved.") : WorkResult<CareerJobDto>.Fail(500, "Saved, but could not be read back.");
    }

    public async Task<WorkResult<CareerJobDto>> SetStatusAsync(CareersActor actor, Guid jobId, string? status, CancellationToken ct = default)
    {
        if (!actor.CanPublish) return WorkResult<CareerJobDto>.Fail(403, "Putting a job on the site or taking it off needs the website.publish permission.");
        if (status is not ("Open" or "Closed" or "Draft")) return WorkResult<CareerJobDto>.Fail(400, "Status must be Open, Closed or Draft.");
        var j = await _db.CareerJobs.FirstOrDefaultAsync(x => x.JobId == jobId, ct);
        if (j == null) return WorkResult<CareerJobDto>.Fail(404, "That job was not found.");
        if (status == "Open" && j.ClosesOn != null && j.ClosesOn < Today)
            return WorkResult<CareerJobDto>.Fail(400, "Its closing date has passed. Change or clear the date first.");
        if (status == "Draft" && j.PublishedAt != null)
            return WorkResult<CareerJobDto>.Fail(400, "This job has been on the site. Close it instead, so its applications stay with it.");

        var now = _now();
        if (status == "Open") { j.PublishedAt ??= now; j.ClosedAt = null; }
        if (status == "Closed") j.ClosedAt = now;
        j.Status = status;
        j.UpdatedByName = actor.Name;
        j.UpdatedAt = now;
        await _db.SaveChangesAsync(ct);
        var msg = status switch
        {
            "Open" => "On the site now. Google is told through the sitemap.",
            "Closed" => "Taken off the site. Its applications stay here.",
            _ => "Back to draft.",
        };
        var r = await JobAsync(j.JobId, ct);
        return WorkResult<CareerJobDto>.Success(r.Data!, msg);
    }

    private static CareerJobDto Dto(CareerJob j, DateOnly today) => new()
    {
        JobId = j.JobId, Slug = j.Slug, Title = j.Title, Team = j.Team, JobType = j.JobType,
        JobTypeLabel = CareerRules.Types.TryGetValue(j.JobType, out var t) ? t : j.JobType,
        Location = j.Location, WorkMode = j.WorkMode, WorkModeLabel = CareerRules.Modes.TryGetValue(j.WorkMode, out var m) ? m : j.WorkMode,
        Experience = j.Experience, Pay = j.Pay, StartsText = j.StartsText, Summary = j.Summary, Duties = j.Duties,
        Requirements = j.Requirements, NiceToHave = j.NiceToHave, Skills = j.Skills, ClosesOn = j.ClosesOn, Status = j.Status,
        Asks = CareerRules.Asks(j.AsksJson), Questions = CareerRules.Questions(j.QuestionsJson), NotifyEmails = j.NotifyEmails,
        SortOrder = j.SortOrder, PublishedAt = j.PublishedAt, ClosedAt = j.ClosedAt, UpdatedByName = j.UpdatedByName, UpdatedAt = j.UpdatedAt,
        PastClosingDate = j.Status == "Open" && j.ClosesOn != null && j.ClosesOn < today,
        PageUrl = $"{SiteBase}/careers/{j.Slug}",
    };

    // ── Applications ────────────────────────────────────────────────────────

    private static WorkResult<T> NoAccess<T>() =>
        WorkResult<T>.Fail(403, "Applications hold people's contact details and résumés, so they need the careers.applications permission.");

    public async Task<WorkResult<CareerApplicationsDto>> ApplicationsAsync(CareersActor actor, Guid? jobId, bool general, string? stage, string? search, CancellationToken ct = default)
    {
        if (!actor.CanSeeApplications) return NoAccess<CareerApplicationsDto>();
        var q = _db.CareerApplications.AsNoTracking().AsQueryable();
        if (general) q = q.Where(a => a.JobId == null);
        else if (jobId != null) q = q.Where(a => a.JobId == jobId);

        var stages = await q.GroupBy(a => a.Stage).Select(g => new { g.Key, N = g.Count() }).ToListAsync(ct);
        if (!string.IsNullOrWhiteSpace(stage) && CareerRules.Stages.ContainsKey(stage)) q = q.Where(a => a.Stage == stage);
        var term = CareerRules.T(search, 100);
        if (term != null)
        {
            var digits = CareerRules.Digits(term);
            q = q.Where(a => a.FullName.Contains(term) || a.Email.Contains(term) || (a.City != null && a.City.Contains(term))
                || (a.College != null && a.College.Contains(term)) || (digits.Length >= 4 && a.Phone.Contains(digits)));
        }

        var rows = await q.OrderByDescending(a => a.ReceivedAt).Take(500).ToListAsync(ct);
        return WorkResult<CareerApplicationsDto>.Success(new CareerApplicationsDto
        {
            Rows = rows.Select(Row).ToList(),
            Stages = CareerRules.Stages.Keys.ToDictionary(k => k, k => stages.FirstOrDefault(s => s.Key == k)?.N ?? 0),
            StageLabels = CareerRules.Stages.ToDictionary(k => k.Key, k => k.Value),
        });
    }

    private static T Fill<T>(T d, CareerApplication a) where T : CareerApplicationRowDto
    {
        d.ApplicationId = a.ApplicationId; d.JobId = a.JobId; d.JobTitle = a.JobTitle; d.FullName = a.FullName; d.City = a.City;
        d.Stage = a.Stage; d.StageLabel = CareerRules.Stages.TryGetValue(a.Stage, out var l) ? l : a.Stage;
        d.ReceivedAt = a.ReceivedAt; d.Seen = a.SeenAt != null;
        return d;
    }

    private static CareerApplicationRowDto Row(CareerApplication a) => Fill(new CareerApplicationRowDto(), a);

    public async Task<WorkResult<CareerApplicationDto>> ApplicationAsync(CareersActor actor, Guid applicationId, CancellationToken ct = default)
    {
        if (!actor.CanSeeApplications) return NoAccess<CareerApplicationDto>();
        var a = await _db.CareerApplications.FirstOrDefaultAsync(x => x.ApplicationId == applicationId, ct);
        if (a == null) return WorkResult<CareerApplicationDto>.Fail(404, "That application was not found.");
        if (a.SeenAt == null) { a.SeenAt = _now(); await _db.SaveChangesAsync(ct); }
        return WorkResult<CareerApplicationDto>.Success(await DetailAsync(a, ct));
    }

    private async Task<CareerApplicationDto> DetailAsync(CareerApplication a, CancellationToken ct)
    {
        var job = a.JobId == null ? null : await _db.CareerJobs.AsNoTracking().FirstOrDefaultAsync(j => j.JobId == a.JobId, ct);
        var questions = CareerRules.Questions(job?.QuestionsJson);
        Dictionary<string, string> answers = new();
        if (!string.IsNullOrWhiteSpace(a.AnswersJson))
        {
            try { answers = JsonSerializer.Deserialize<Dictionary<string, string>>(a.AnswersJson) ?? new(); } catch (JsonException) { }
        }
        var notes = await _db.CareerApplicationNotes.AsNoTracking().Where(n => n.ApplicationId == a.ApplicationId)
            .OrderBy(n => n.CreatedAt).ToListAsync(ct);

        var d = Fill(new CareerApplicationDto(), a);
        d.Email = a.Email; d.Phone = a.Phone; d.College = a.College; d.GraduationYear = a.GraduationYear;
        d.Links = CareerRules.Split(a.Links); d.NoticePeriod = a.NoticePeriod; d.Letter = a.Letter;
        d.LetterFile = a.LetterFileKey == null ? null : new CareerFileDto { Name = a.LetterFileName ?? "letter", Type = a.LetterFileType ?? "", Size = a.LetterFileSize ?? 0 };
        d.Resume = a.ResumeKey == null ? null : new CareerFileDto { Name = a.ResumeName ?? "resume", Type = a.ResumeType ?? "", Size = a.ResumeSize ?? 0 };
        d.Answers = answers.Select(kv => new CareerAnswerDto { Label = questions.FirstOrDefault(q => q.Id == kv.Key)?.Label ?? kv.Key, Value = kv.Value }).ToList();
        d.Notes = notes.Select(n => new CareerNoteDto { NoteId = n.NoteId, Body = n.Body, ByName = n.ByName, CreatedAt = n.CreatedAt }).ToList();
        d.SourcePage = a.SourcePage; d.UpdatedByName = a.UpdatedByName; d.UpdatedAt = a.UpdatedAt;
        var closed = job?.ClosedAt;
        d.RemoveAfter = a.JobId == null
            ? DateOnly.FromDateTime(a.ReceivedAt.AddMonths(CareerRules.KeepMonthsAfterClose))
            : closed == null ? null : DateOnly.FromDateTime(closed.Value.AddMonths(CareerRules.KeepMonthsAfterClose));
        return d;
    }

    public async Task<WorkResult<CareerApplicationDto>> SetStageAsync(CareersActor actor, Guid applicationId, string? stage, CancellationToken ct = default)
    {
        if (!actor.CanSeeApplications) return NoAccess<CareerApplicationDto>();
        if (stage == null || !CareerRules.Stages.ContainsKey(stage)) return WorkResult<CareerApplicationDto>.Fail(400, "Unknown stage.");
        var a = await _db.CareerApplications.FirstOrDefaultAsync(x => x.ApplicationId == applicationId, ct);
        if (a == null) return WorkResult<CareerApplicationDto>.Fail(404, "That application was not found.");
        a.Stage = stage;
        a.SeenAt ??= _now();
        a.UpdatedByName = actor.Name;
        a.UpdatedAt = _now();
        await _db.SaveChangesAsync(ct);
        return WorkResult<CareerApplicationDto>.Success(await DetailAsync(a, ct), $"Moved to {CareerRules.Stages[stage]}.");
    }

    public async Task<WorkResult<CareerApplicationDto>> AddNoteAsync(CareersActor actor, Guid applicationId, string? body, CancellationToken ct = default)
    {
        if (!actor.CanSeeApplications) return NoAccess<CareerApplicationDto>();
        var text = CareerRules.T(body, 2000);
        if (text == null) return WorkResult<CareerApplicationDto>.Fail(400, "Write the note first.");
        var a = await _db.CareerApplications.FirstOrDefaultAsync(x => x.ApplicationId == applicationId, ct);
        if (a == null) return WorkResult<CareerApplicationDto>.Fail(404, "That application was not found.");
        _db.CareerApplicationNotes.Add(new CareerApplicationNote { NoteId = Guid.NewGuid(), ApplicationId = applicationId, Body = text, ByName = actor.Name, CreatedAt = _now() });
        await _db.SaveChangesAsync(ct);
        return WorkResult<CareerApplicationDto>.Success(await DetailAsync(a, ct), "Note added.");
    }

    public async Task<WorkResult<(Stream Content, string Name, string Type)>> FileAsync(CareersActor actor, Guid applicationId, string which, CancellationToken ct = default)
    {
        if (!actor.CanSeeApplications) return NoAccess<(Stream, string, string)>();
        var a = await _db.CareerApplications.AsNoTracking().FirstOrDefaultAsync(x => x.ApplicationId == applicationId, ct);
        if (a == null) return WorkResult<(Stream, string, string)>.Fail(404, "That application was not found.");
        var (key, name, type) = which == "letter" ? (a.LetterFileKey, a.LetterFileName, a.LetterFileType) : (a.ResumeKey, a.ResumeName, a.ResumeType);
        if (key == null) return WorkResult<(Stream, string, string)>.Fail(404, "No file was sent with this application.");
        try
        {
            var stream = await _files.OpenAsync(key);
            return WorkResult<(Stream, string, string)>.Success((stream, name ?? "file", type ?? "application/octet-stream"));
        }
        catch (DocStorageException ex)
        {
            return WorkResult<(Stream, string, string)>.Fail(502, ex.Message);
        }
    }

    // ── nexeagle.com ────────────────────────────────────────────────────────

    public async Task<List<PublicCareerJobDto>> OpenJobsAsync(CancellationToken ct = default)
    {
        var today = Today;
        var jobs = await _db.CareerJobs.AsNoTracking().Where(j => j.Status == "Open").ToListAsync(ct);
        return jobs.Where(j => CareerRules.OnSite(j.Status, j.ClosesOn, today))
            .OrderBy(j => j.SortOrder).ThenByDescending(j => j.PublishedAt).Select(Public).ToList();
    }

    public async Task<PublicCareerJobDto?> OpenJobAsync(string slug, CancellationToken ct = default)
    {
        var key = CareerRules.Slug(slug);
        var j = await _db.CareerJobs.AsNoTracking().FirstOrDefaultAsync(x => x.Slug == key && x.Status == "Open", ct);
        return j != null && CareerRules.OnSite(j.Status, j.ClosesOn, Today) ? Public(j) : null;
    }

    private static PublicCareerJobDto Public(CareerJob j) => new()
    {
        Slug = j.Slug, Title = j.Title, Team = j.Team, JobType = j.JobType,
        JobTypeLabel = CareerRules.Types.TryGetValue(j.JobType, out var t) ? t : j.JobType,
        Location = j.Location, WorkMode = j.WorkMode, WorkModeLabel = CareerRules.Modes.TryGetValue(j.WorkMode, out var m) ? m : j.WorkMode,
        Experience = j.Experience, Pay = j.Pay, StartsText = j.StartsText, Summary = j.Summary,
        Duties = CareerRules.Split(j.Duties), Requirements = CareerRules.Split(j.Requirements), NiceToHave = CareerRules.Split(j.NiceToHave),
        Skills = CareerRules.Tags(j.Skills), ClosesOn = j.ClosesOn, PublishedAt = j.PublishedAt, UpdatedAt = j.UpdatedAt,
        Asks = CareerRules.Asks(j.AsksJson), Questions = CareerRules.Questions(j.QuestionsJson),
    };

    /// <summary>A general application asks for a résumé and a letter; nothing else is required.</summary>
    private static readonly CareerAsks GeneralAsks = new() { Resume = "Required", Letter = "Required", Links = "Optional", Education = "Optional", Notice = "Optional" };

    private bool Allowed(string bucket, int max, TimeSpan window)
    {
        var now = _now();
        var q = Recent.GetOrAdd(bucket, _ => new Queue<DateTime>());
        lock (q)
        {
            while (q.Count > 0 && now - q.Peek() > window) q.Dequeue();
            if (q.Count >= max) return false;
            q.Enqueue(now);
            return true;
        }
    }

    public async Task<WorkResult<Guid?>> ApplyAsync(string slug, CareerApplicationForm f, string? clientIp, CancellationToken ct = default)
    {
        if (!string.IsNullOrEmpty(f.Website)) return WorkResult<Guid?>.Success(null, "Thank you.");   // honeypot: quietly dropped

        CareerJob? job = null;
        var key = CareerRules.Slug(slug);
        if (key != GeneralSlug)
        {
            job = await _db.CareerJobs.AsNoTracking().FirstOrDefaultAsync(x => x.Slug == key, ct);
            if (job == null || !CareerRules.OnSite(job.Status, job.ClosesOn, Today))
                return WorkResult<Guid?>.Fail(410, "This role has closed. You can still send a general application from the careers page.");
        }
        var asks = job == null ? GeneralAsks : CareerRules.Asks(job.AsksJson);
        var questions = job == null ? new List<CareerQuestion>() : CareerRules.Questions(job.QuestionsJson);

        var error = CareerRules.CheckApplication(asks, questions, f);
        if (error != null) return WorkResult<Guid?>.Fail(400, error);
        if ((f.Resume != null || f.LetterFile != null) && !_files.IsConfigured)
            return WorkResult<Guid?>.Fail(503, "Files cannot be received just now. Please email your application to info@nexeagle.com.");

        var email = CareerRules.T(f.Email, 200)!.ToLowerInvariant();
        if (!Allowed($"ip:{clientIp ?? "unknown"}", 5, TimeSpan.FromHours(1)) || !Allowed($"email:{email}", 3, TimeSpan.FromDays(1)) || !Allowed("all", 400, TimeSpan.FromDays(1)))
            return WorkResult<Guid?>.Fail(429, "We have already received applications from you today. If something went wrong, email info@nexeagle.com.");

        var a = new CareerApplication
        {
            ApplicationId = Guid.NewGuid(), JobId = job?.JobId, JobTitle = job?.Title ?? "General application",
            FullName = CareerRules.T(f.FullName, 150)!, Email = email, Phone = CareerRules.T(f.Phone, 30)!,
            City = CareerRules.T(f.City, 100), College = asks.Education == "Off" ? null : CareerRules.T(f.College, 200),
            GraduationYear = asks.Education == "Off" ? null : CareerRules.GradYear(f.GraduationYear),
            Links = asks.Links == "Off" ? null : CareerRules.CleanLinks(f.Links),
            NoticePeriod = asks.Notice == "Off" ? null : CareerRules.T(f.NoticePeriod, 100),
            Letter = asks.Letter == "Off" ? null : CareerRules.T(f.Letter, 8000),
            Consent = f.Consent, SourcePage = CareerRules.T(f.SourcePage, 300), Stage = "New", ReceivedAt = _now(),
        };
        var answers = questions.Where(q => f.Answers != null && f.Answers.ContainsKey(q.Id))
            .ToDictionary(q => q.Id, q => CareerRules.T(f.Answers![q.Id], 1000) ?? "");
        answers = answers.Where(kv => kv.Value.Length > 0).ToDictionary(kv => kv.Key, kv => kv.Value);
        if (answers.Count > 0) a.AnswersJson = JsonSerializer.Serialize(answers);

        try
        {
            if (f.Resume != null && asks.Resume != "Off")
            {
                var type = CareerRules.FileType(f.Resume)!;
                a.ResumeKey = $"careers/{a.ApplicationId:N}/resume{CareerRules.Extension(type)}";
                a.ResumeName = CareerRules.SafeName(f.Resume.FileName, type); a.ResumeType = type; a.ResumeSize = f.Resume.Bytes.Length;
                await _files.SaveAsync(a.ResumeKey, new MemoryStream(f.Resume.Bytes), type);
            }
            if (f.LetterFile != null && asks.Letter != "Off")
            {
                var type = CareerRules.FileType(f.LetterFile)!;
                a.LetterFileKey = $"careers/{a.ApplicationId:N}/letter{CareerRules.Extension(type)}";
                a.LetterFileName = CareerRules.SafeName(f.LetterFile.FileName, type); a.LetterFileType = type; a.LetterFileSize = f.LetterFile.Bytes.Length;
                await _files.SaveAsync(a.LetterFileKey, new MemoryStream(f.LetterFile.Bytes), type);
            }
        }
        catch (DocStorageException ex)
        {
            _logger.LogError(ex, "Careers: files for an application could not be saved.");
            return WorkResult<Guid?>.Fail(503, "Your files could not be received just now. Please try again in a few minutes, or email info@nexeagle.com.");
        }

        _db.CareerApplications.Add(a);
        await _db.SaveChangesAsync(ct);

        await SendReceiptAsync(a);
        await SendAlertAsync(a, job);
        return WorkResult<Guid?>.Success(a.ApplicationId, "Thank you. Your application has reached the NexEagle team.");
    }

    private async Task SendReceiptAsync(CareerApplication a)
    {
        var html = $@"<p>Dear {CareerRules.Html(a.FullName)},</p>
<p>Thank you for applying to NexEagle for <b>{CareerRules.Html(a.JobTitle)}</b>. Your application has reached the team.</p>
<p>The team reads every application. If your experience fits the role, someone will contact you by email or phone to arrange a conversation.</p>
<p>If you need to add something, reply to this email.</p>
<p>NexEagle<br/><a href=""{SiteBase}/careers"">nexeagle.com/careers</a></p>";
        var sent = await _email.SendAsync(a.Email, $"Your application to NexEagle: {a.JobTitle}", html, _config["Careers:ReplyTo"]);
        if (!sent) _logger.LogWarning("Careers: receipt email not sent for application {Id}.", a.ApplicationId);
    }

    private async Task SendAlertAsync(CareerApplication a, CareerJob? job)
    {
        var list = job?.NotifyEmails ?? _config["Careers:NotifyEmails"];
        if (string.IsNullOrWhiteSpace(list)) return;
        var cms = (_config["Careers:CmsUrl"] ?? "https://cms.nexeagle.com").TrimEnd('/');
        // No résumé or contact details in the email: those stay in the CMS, behind careers.applications.
        var html = $@"<p>A new application for <b>{CareerRules.Html(a.JobTitle)}</b> from {CareerRules.Html(a.FullName)}{(a.City == null ? "" : ", " + CareerRules.Html(a.City))}.</p>
<p><a href=""{cms}/website/applications?id={a.ApplicationId}"">Open it in the CMS</a></p>";
        foreach (var to in list.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            await _email.SendAsync(to, $"New application: {a.JobTitle}", html);
    }

    // ── Clean-up ────────────────────────────────────────────────────────────

    public async Task<int> PurgeAsync(CancellationToken ct = default)
    {
        var cutoff = _now().AddMonths(-CareerRules.KeepMonthsAfterClose);
        var closedJobs = await _db.CareerJobs.AsNoTracking().Where(j => j.Status == "Closed" && j.ClosedAt != null && j.ClosedAt < cutoff)
            .Select(j => j.JobId).ToListAsync(ct);
        var old = await _db.CareerApplications
            .Where(a => (a.JobId == null && a.ReceivedAt < cutoff) || (a.JobId != null && closedJobs.Contains(a.JobId.Value)))
            .Take(200).ToListAsync(ct);
        foreach (var a in old)
        {
            foreach (var k in new[] { a.ResumeKey, a.LetterFileKey })
            {
                if (k == null) continue;
                try { await _files.DeleteAsync(k); }
                catch (DocStorageException ex) { _logger.LogWarning(ex, "Careers clean-up: a file could not be removed; the row stays for the next run."); goto next; }
            }
            _db.CareerApplicationNotes.RemoveRange(_db.CareerApplicationNotes.Where(n => n.ApplicationId == a.ApplicationId));
            _db.CareerApplications.Remove(a);
            next:;
        }
        await _db.SaveChangesAsync(ct);
        return old.Count;
    }
}
