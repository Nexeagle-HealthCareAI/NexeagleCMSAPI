using System.Text.Json;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using CMSAPI.Application.Services;
using CMSAPI.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CMSAPI.Data.Website;

/// <summary>See IFactsService.</summary>
public class FactsService : IFactsService
{
    private readonly CmsDbContext _db;
    private readonly IWebsiteFetcher _fetch;
    private readonly ILogger<FactsService>? _logger;
    private readonly Func<DateTime> _now;
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    public FactsService(CmsDbContext db, IWebsiteFetcher fetch, ILogger<FactsService> logger) : this(db, fetch, logger, () => DateTime.UtcNow) { }

    internal FactsService(CmsDbContext db, IWebsiteFetcher fetch, ILogger<FactsService>? logger, Func<DateTime> now)
    {
        _db = db; _fetch = fetch; _logger = logger; _now = now;
    }

    private const string NeedEdit = "Changing facts and listings needs the website.edit permission.";

    private static SiteFactDto Dto(SiteFact f) => new()
    {
        FactId = f.FactId, Key = f.Key, Label = f.Label, Kind = f.Kind, Value = f.Value, Product = f.Product, IsActive = f.IsActive,
        AlsoAccept = (f.AlsoAccept ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(),
        UpdatedBy = f.UpdatedBy, UpdatedAt = f.UpdatedAt,
    };

    private static FactSourceDto Dto(SiteFactSource s)
    {
        var findings = new List<FactFindingDto>();
        if (!string.IsNullOrWhiteSpace(s.ResultJson))
            try { findings = JsonSerializer.Deserialize<List<FactFindingDto>>(s.ResultJson, Web) ?? new(); } catch (JsonException) { }
        return new FactSourceDto
        {
            SourceId = s.SourceId, Kind = s.Kind, Name = s.Name, Url = s.Url, Status = s.Status, Note = s.Note, CheckedAt = s.CheckedAt, CheckHttp = s.CheckHttp,
            ReadProblem = s.CheckedAt != null && s.ResultJson == null ? (s.CheckHttp is > 0 ? $"It answered {s.CheckHttp}: the page could not be read (some directories block automatic reading)." : "It could not be reached.") : null,
            Clashes = s.ClashCount ?? 0, Findings = findings, UpdatedBy = s.UpdatedBy,
        };
    }

    public async Task<SiteFactsDto> GetAsync(string site, CancellationToken ct = default)
    {
        var s = WebsiteRules.SiteOrDefault(site);
        var facts = await _db.SiteFacts.AsNoTracking().Where(f => f.Site == s).OrderBy(f => f.SortOrder).ThenBy(f => f.Label).ToListAsync(ct);
        var sources = await _db.SiteFactSources.AsNoTracking().Where(x => x.Site == s).OrderBy(x => x.Name).ToListAsync(ct);
        var dto = new SiteFactsDto
        {
            Site = s, Facts = facts.Select(Dto).ToList(),
            Pages = sources.Where(x => x.Kind == "page").Select(Dto).ToList(),
            Directories = sources.Where(x => x.Kind == "directory").OrderBy(x => x.Status == "live" ? 0 : x.Status == "wrong" ? 1 : x.Status == "submitted" ? 2 : 3).ThenBy(x => x.Name).Select(Dto).ToList(),
            LastCheckedAt = sources.Max(x => x.CheckedAt),
        };
        dto.Clashes = dto.Pages.Concat(dto.Directories).Sum(x => x.Clashes);
        dto.ListedLive = dto.Directories.Count(x => x.Status == "live");
        dto.NotListed = dto.Directories.Count(x => x.Status == "not-listed");
        return dto;
    }

    public async Task<WorkResult<SiteFactDto>> SaveFactAsync(WebsiteActor actor, SiteFactSave save, CancellationToken ct = default)
    {
        if (!actor.CanEdit) return WorkResult<SiteFactDto>.Fail(403, NeedEdit);
        if (FactRules.FactProblem(save) is { } p) return WorkResult<SiteFactDto>.Fail(400, p);
        var site = WebsiteRules.SiteOrDefault(save.Site);
        var key = save.Key.Trim().ToLowerInvariant();
        var row = await _db.SiteFacts.FirstOrDefaultAsync(f => f.Site == site && f.Key == key, ct);
        if (row == null)
        {
            row = new SiteFact { FactId = Guid.NewGuid(), Site = site, Key = key, SortOrder = 100 };
            _db.SiteFacts.Add(row);
        }
        row.Label = string.IsNullOrWhiteSpace(save.Label) ? (row.Label.Length > 0 ? row.Label : key) : save.Label.Trim()[..Math.Min(100, save.Label.Trim().Length)];
        row.Kind = save.Kind ?? row.Kind;
        row.Value = save.Value.Trim();
        row.Product = string.IsNullOrWhiteSpace(save.Product) ? null : save.Product.Trim();
        if (save.AlsoAccept != null) row.AlsoAccept = string.Join("\n", save.AlsoAccept.Select(a => a.Trim()).Where(a => a.Length > 0).Take(10));
        if (save.IsActive != null) row.IsActive = save.IsActive.Value;
        row.UpdatedBy = actor.Name;
        row.UpdatedAt = _now();
        await _db.SaveChangesAsync(ct);
        return WorkResult<SiteFactDto>.Success(Dto(row), "Saved. The next check reads every page and listing against it.");
    }

    public async Task<WorkResult<FactSourceDto>> SaveSourceAsync(WebsiteActor actor, FactSourceSave save, CancellationToken ct = default)
    {
        if (!actor.CanEdit) return WorkResult<FactSourceDto>.Fail(403, NeedEdit);
        var site = WebsiteRules.SiteOrDefault(save.Site);
        var name = (save.Name ?? "").Trim();
        if (name.Length is < 2 or > 100) return WorkResult<FactSourceDto>.Fail(400, "Give the page or directory a name (up to 100 characters).");
        if (save.Status != null && !FactRules.Statuses.Contains(save.Status)) return WorkResult<FactSourceDto>.Fail(400, "The state is live, not-listed, submitted or wrong.");
        var url = save.Url?.Trim();
        if (!string.IsNullOrEmpty(url) && !FactRules.UrlOk(url)) return WorkResult<FactSourceDto>.Fail(400, $"\"{url}\" is not a web address.");
        var row = await _db.SiteFactSources.FirstOrDefaultAsync(x => x.Site == site && x.Name == name, ct);
        if (row == null)
        {
            var kind = save.Kind ?? "directory";
            if (kind is not ("page" or "directory")) return WorkResult<FactSourceDto>.Fail(400, "A source is a page or a directory.");
            row = new SiteFactSource { SourceId = Guid.NewGuid(), Site = site, Name = name, Kind = kind, Status = kind == "page" ? "live" : "not-listed" };
            _db.SiteFactSources.Add(row);
        }
        if (save.Url != null)
        {
            row.Url = string.IsNullOrEmpty(url) ? null : url;
            row.CheckedAt = null; row.CheckHttp = null; row.ResultJson = null; row.ClashCount = null;   // read again at the next check
        }
        if (save.Status != null) row.Status = save.Status;
        if (save.Note != null) row.Note = save.Note.Trim().Length == 0 ? null : save.Note.Trim()[..Math.Min(600, save.Note.Trim().Length)];
        if (row.Kind == "directory" && row.Status == "live" && row.Url == null)
            return WorkResult<FactSourceDto>.Fail(400, "A live listing needs its address, so the CMS can read it.");
        row.UpdatedBy = actor.Name;
        row.UpdatedAt = _now();
        await _db.SaveChangesAsync(ct);
        return WorkResult<FactSourceDto>.Success(Dto(row), "Saved.");
    }

    public async Task<WorkResult<SiteFactsDto>> CheckAsync(string site, bool onlyDue, CancellationToken ct = default)
    {
        var s = WebsiteRules.SiteOrDefault(site);
        var facts = (await _db.SiteFacts.AsNoTracking().Where(f => f.Site == s && f.IsActive).ToListAsync(ct)).Select(Dto).ToList();
        var due = _now().AddDays(-7);
        var sources = await _db.SiteFactSources.Where(x => x.Site == s && x.Url != null && x.Status != "not-listed" && (!onlyDue || x.CheckedAt == null || x.CheckedAt < due)).ToListAsync(ct);
        foreach (var src in sources)
        {
            var (status, html, _, error) = await _fetch.PageAsync(src.Url!, ct);
            src.CheckedAt = _now();
            src.CheckHttp = status;
            if (error != null || status is < 200 or >= 400 || string.IsNullOrWhiteSpace(html))
            {
                src.ResultJson = null; src.ClashCount = null;
                _logger?.LogInformation("Facts: {Name} ({Url}) answered {Status} {Error}", src.Name, src.Url, status, error);
                continue;
            }
            var findings = FactRules.CheckAll(facts, FactRules.Words(html));
            src.ResultJson = JsonSerializer.Serialize(findings, Web);
            src.ClashCount = findings.Count(f => f.State == "clash");
        }
        await _db.SaveChangesAsync(ct);
        return WorkResult<SiteFactsDto>.Success(await GetAsync(s, ct), sources.Count == 0 ? "Nothing was due." : $"Read {sources.Count} page(s) and listing(s).");
    }

    public async Task<List<FixItemDto>> TasksAsync(string site, CancellationToken ct = default)
    {
        var s = WebsiteRules.SiteOrDefault(site);
        var d = await GetAsync(s, ct);
        var items = new List<FixItemDto>();
        foreach (var src in d.Pages.Concat(d.Directories).Where(x => x.Clashes > 0).Take(6))
        {
            var what = string.Join("; ", src.Findings.Where(f => f.State == "clash").Select(f => $"{f.Label}: {f.Seen}"));
            items.Add(new FixItemDto
            {
                Kind = "fact-clash", Priority = 2, Label = src.Name, Impressions = 0,
                Title = $"{src.Name} gives a different {string.Join(" and ", src.Findings.Where(f => f.State == "clash").Select(f => f.Label.ToLowerInvariant()))}",
                Detail = what + ". AI assistants repeat what they read, so one wrong copy spreads.",
                Action = src.Kind == "page" ? "Fix the page (Pages, or a code change), or correct the fact if the page is right." : "Correct the listing on that directory, then mark it live again.",
            });
        }
        foreach (var w in d.Directories.Where(x => x.Status == "wrong" && x.Clashes == 0).Take(3))
            items.Add(new FixItemDto { Kind = "fact-clash", Priority = 3, Label = w.Name, Title = $"{w.Name} listing is marked wrong", Detail = w.Note ?? "Someone marked it wrong.", Action = "Correct it on the directory, then mark it live." });
        return items;
    }
}
