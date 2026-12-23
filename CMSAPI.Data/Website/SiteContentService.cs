using System.Text.Json;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using CMSAPI.Application.Services;
using CMSAPI.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace CMSAPI.Data.Website;

/// <summary>
/// Manage Website → Site content (script 57). Rules in SiteContentRules. Saving writes a draft only; nothing reaches
/// nexeagle.com until a person with website.publish publishes it. Only nexeagle.com has site content for now.
/// </summary>
public class SiteContentService : ISiteContentService
{
    private readonly CmsDbContext _db;
    private readonly Func<DateTime> _now;

    public SiteContentService(CmsDbContext db) : this(db, () => DateTime.UtcNow) { }
    internal SiteContentService(CmsDbContext db, Func<DateTime> now) { _db = db; _now = now; }

    private static string? SiteKey(string? site) => (site ?? "nexeagle").Trim().ToLowerInvariant() == "nexeagle" ? "nexeagle" : null;
    private static WorkResult<T> NoSite<T>() => WorkResult<T>.Fail(400, "Site content is for nexeagle.com only.");

    private static JsonElement SiteCode(string key) => SiteContentRules.Check(key, SiteContentRules.Default(key)).Clean!.Value;

    private static SiteContentSectionDto Dto(string key, SiteContentSection? row)
    {
        var meta = SiteContentRules.Sections.First(s => s.Key == key);
        var published = row?.PublishedJson != null ? SiteContentRules.Read(row.PublishedJson) : SiteCode(key);
        var draft = row?.DraftJson != null ? SiteContentRules.Read(row.DraftJson) : published;
        return new SiteContentSectionDto
        {
            Key = key, Name = meta.Name, Where = meta.Where, Draft = draft, Published = published,
            Changed = !SiteContentRules.Same(draft, published), FromSiteCode = row?.PublishedJson == null,
            DraftByName = row?.DraftByName, DraftAt = row?.DraftAt, PublishedByName = row?.PublishedByName, PublishedAt = row?.PublishedAt,
        };
    }

    public async Task<WorkResult<SiteContentDto>> GetAsync(string? site, CancellationToken ct = default)
    {
        var s = SiteKey(site);
        if (s == null) return NoSite<SiteContentDto>();
        var rows = await _db.SiteContentSections.AsNoTracking().Where(r => r.Site == s).ToListAsync(ct);
        return WorkResult<SiteContentDto>.Success(new SiteContentDto
        {
            Site = s,
            Sections = SiteContentRules.Sections.Select(m => Dto(m.Key, rows.FirstOrDefault(r => r.SectionKey == m.Key))).ToList(),
        });
    }

    public async Task<WorkResult<SiteContentSectionDto>> SaveDraftAsync(WebsiteActor actor, string? site, string key, JsonElement value, CancellationToken ct = default)
    {
        if (!actor.CanEdit) return WorkResult<SiteContentSectionDto>.Fail(403, "Needs the website.edit permission.");
        var s = SiteKey(site);
        if (s == null) return NoSite<SiteContentSectionDto>();
        if (!SiteContentRules.Known(key)) return WorkResult<SiteContentSectionDto>.Fail(404, "Unknown section.");
        var (clean, error) = SiteContentRules.Check(key, value);
        if (error != null) return WorkResult<SiteContentSectionDto>.Fail(400, error);

        var row = await _db.SiteContentSections.FirstOrDefaultAsync(r => r.Site == s && r.SectionKey == key, ct);
        if (row == null) { row = new SiteContentSection { Site = s, SectionKey = key }; _db.SiteContentSections.Add(row); }
        row.DraftJson = SiteContentRules.Write(clean!.Value);
        row.DraftByName = actor.Name;
        row.DraftAt = _now();
        await _db.SaveChangesAsync(ct);
        var dto = Dto(key, row);
        return WorkResult<SiteContentSectionDto>.Success(dto, dto.Changed ? "Saved as a draft. nexeagle.com changes when it is published." : "Saved. It is the same as the site.");
    }

    public async Task<WorkResult<SiteContentSectionDto>> DiscardAsync(WebsiteActor actor, string? site, string key, CancellationToken ct = default)
    {
        if (!actor.CanEdit) return WorkResult<SiteContentSectionDto>.Fail(403, "Needs the website.edit permission.");
        var s = SiteKey(site);
        if (s == null) return NoSite<SiteContentSectionDto>();
        if (!SiteContentRules.Known(key)) return WorkResult<SiteContentSectionDto>.Fail(404, "Unknown section.");
        var row = await _db.SiteContentSections.FirstOrDefaultAsync(r => r.Site == s && r.SectionKey == key, ct);
        if (row != null)
        {
            row.DraftJson = null; row.DraftByName = null; row.DraftAt = null;
            if (row.PublishedJson == null) _db.SiteContentSections.Remove(row);
            await _db.SaveChangesAsync(ct);
        }
        return WorkResult<SiteContentSectionDto>.Success(Dto(key, row?.PublishedJson == null ? null : row), "Draft discarded: back to what the site shows.");
    }

    public async Task<WorkResult<SiteContentDto>> PublishAsync(WebsiteActor actor, string? site, IReadOnlyList<string>? keys, CancellationToken ct = default)
    {
        if (!actor.CanPublish) return WorkResult<SiteContentDto>.Fail(403, "Publishing to nexeagle.com needs the website.publish permission.");
        var s = SiteKey(site);
        if (s == null) return NoSite<SiteContentDto>();
        var want = keys is { Count: > 0 } ? keys.Where(SiteContentRules.Known).ToHashSet() : SiteContentRules.Sections.Select(x => x.Key).ToHashSet();
        var rows = await _db.SiteContentSections.Where(r => r.Site == s && r.DraftJson != null).ToListAsync(ct);
        var done = new List<string>();
        foreach (var row in rows.Where(r => want.Contains(r.SectionKey)))
        {
            // Check again: a rule may have tightened since the draft was saved.
            var (clean, error) = SiteContentRules.Check(row.SectionKey, SiteContentRules.Read(row.DraftJson!));
            if (error != null) return WorkResult<SiteContentDto>.Fail(400, $"{SiteContentRules.Sections.First(x => x.Key == row.SectionKey).Name}: {error}");
            var published = row.PublishedJson != null ? SiteContentRules.Read(row.PublishedJson) : SiteCode(row.SectionKey);
            if (!SiteContentRules.Same(clean!.Value, published) || row.PublishedJson == null) done.Add(SiteContentRules.Sections.First(x => x.Key == row.SectionKey).Name);
            row.PublishedJson = SiteContentRules.Write(clean.Value);
            row.PublishedByName = actor.Name;
            row.PublishedAt = _now();
            row.DraftJson = null; row.DraftByName = null; row.DraftAt = null;
        }
        await _db.SaveChangesAsync(ct);
        var all = await GetAsync(s, ct);
        return WorkResult<SiteContentDto>.Success(all.Data!, done.Count == 0 ? "Nothing to publish." :
            $"Published: {string.Join(", ", done)}. nexeagle.com shows it within five minutes.");
    }

    public async Task<Dictionary<string, JsonElement>> PublishedAsync(string? site, CancellationToken ct = default)
    {
        var s = SiteKey(site);
        if (s == null) return new();
        var rows = await _db.SiteContentSections.AsNoTracking().Where(r => r.Site == s && r.PublishedJson != null).ToListAsync(ct);
        return rows.Where(r => SiteContentRules.Known(r.SectionKey)).ToDictionary(r => r.SectionKey, r => SiteContentRules.Read(r.PublishedJson!));
    }
}
