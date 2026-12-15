using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using CMSAPI.Application.Services;
using CMSAPI.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace CMSAPI.Data.Website;

/// <summary>
/// Doctors found on Google Maps as a call list (script 53). Rules in PlaceLeadRules. Searching keeps only place IDs;
/// the list reads each place's details from Google when it is shown (kept in memory for a few minutes so paging back and
/// forth does not ask Google again), and the team records what came of each call.
/// </summary>
public class GoogleDoctorLeadService : IGoogleDoctorLeadService
{
    private const int PageSize = 20;
    private readonly CmsDbContext _db;
    private readonly IWebsiteFetcher _fetch;
    private readonly IMemoryCache _cache;
    private readonly Func<DateTime> _now;

    public GoogleDoctorLeadService(CmsDbContext db, IWebsiteFetcher fetch, IMemoryCache cache) : this(db, fetch, cache, () => DateTime.UtcNow) { }

    internal GoogleDoctorLeadService(CmsDbContext db, IWebsiteFetcher fetch, IMemoryCache cache, Func<DateTime> now)
    {
        _db = db;
        _fetch = fetch;
        _cache = cache;
        _now = now;
    }

    private static GoogleDoctorLeadDto Dto(GooglePlaceLead l, GooglePlaceNowDto? now) => new()
    {
        PlaceId = l.PlaceId, Town = l.Town, Speciality = l.Speciality, Status = l.Status,
        StatusLabel = PlaceLeadRules.Statuses.GetValueOrDefault(l.Status, l.Status), Note = l.Note, DoctorsAdded = l.DoctorsAdded,
        UpdatedByName = l.UpdatedByName, UpdatedAt = l.UpdatedAt, FoundAt = l.FoundAt, Google = now,
    };

    private async Task<GooglePlaceNowDto?> NowAsync(string placeId, CancellationToken ct)
    {
        if (_cache.TryGetValue($"place:{placeId}", out GooglePlaceNowDto? hit)) return hit;
        var (status, body) = await _fetch.PlaceDetailsAsync(placeId, ct);
        var dto = status == 200 ? PlaceLeadRules.ReadDetails(body) : null;
        if (dto != null) _cache.Set($"place:{placeId}", dto, TimeSpan.FromMinutes(10));
        return dto;
    }

    public Task<GooglePlaceNowDto?> PlaceAsync(string placeId, CancellationToken ct = default) =>
        _fetch.PlacesConfigured && !string.IsNullOrWhiteSpace(placeId) ? NowAsync(placeId.Trim(), ct) : Task.FromResult<GooglePlaceNowDto?>(null);

    public async Task<List<GoogleDoctorTownDto>> TownsAsync(CancellationToken ct = default)
    {
        var rows = await _db.GooglePlaceLeads.AsNoTracking().Select(l => new { l.Town, l.Status, l.DoctorsAdded }).ToListAsync(ct);
        return PlaceLeadRules.Towns.Select(t => new GoogleDoctorTownDto
        {
            Key = t.Key, Name = t.Name,
            Found = rows.Count(r => r.Town == t.Name),
            ToCall = rows.Count(r => r.Town == t.Name && PlaceLeadRules.Open(r.Status)),
            Added = rows.Count(r => r.Town == t.Name && r.Status == "Added"),
            DoctorsAdded = rows.Where(r => r.Town == t.Name).Sum(r => r.DoctorsAdded),
        }).ToList();
    }

    public async Task<GoogleDoctorLeadsDto> ListAsync(string? town, string? status, int page, CancellationToken ct = default)
    {
        var q = _db.GooglePlaceLeads.AsNoTracking().AsQueryable();
        var t = PlaceLeadRules.Town(town);
        if (t != null) { var name = t.Value.Name; q = q.Where(l => l.Town == name); }
        if (status == "open") q = q.Where(l => l.Status == "ToCall" || l.Status == "NoAnswer" || l.Status == "CallBack");
        else if (!string.IsNullOrWhiteSpace(status) && PlaceLeadRules.Statuses.ContainsKey(status)) q = q.Where(l => l.Status == status);
        var total = await q.CountAsync(ct);
        page = Math.Max(1, page);
        // Hospitals first (each can name all its doctors), then call backs, then the rest in the order they were found.
        var rows = await q.OrderBy(l => l.Status == "CallBack" ? 0 : l.Speciality == "Hospital" ? 1 : 2).ThenBy(l => l.FoundAt).ThenBy(l => l.PlaceId)
            .Skip((page - 1) * PageSize).Take(PageSize).ToListAsync(ct);
        var items = new List<GoogleDoctorLeadDto>();
        foreach (var r in rows) items.Add(Dto(r, _fetch.PlacesConfigured ? await NowAsync(r.PlaceId, ct) : null));
        return new GoogleDoctorLeadsDto
        {
            Configured = _fetch.PlacesConfigured, Towns = await TownsAsync(ct), Items = items, Total = total, Page = page, PageSize = PageSize,
            Statuses = PlaceLeadRules.Statuses.ToDictionary(k => k.Key, k => k.Value),
        };
    }

    public async Task<WorkResult<GoogleDoctorSearchDto>> SearchAsync(WebsiteActor actor, string town, CancellationToken ct = default)
    {
        if (!actor.CanEdit) return WorkResult<GoogleDoctorSearchDto>.Fail(403, "Searching Google needs website.edit.");
        var t = PlaceLeadRules.Town(town);
        if (t == null) return WorkResult<GoogleDoctorSearchDto>.Fail(400, $"Choose a town: {string.Join(", ", PlaceLeadRules.Towns.Select(x => x.Name))}.");
        if (!_fetch.PlacesConfigured) return WorkResult<GoogleDoctorSearchDto>.Fail(503, "Add Google:PlacesApiKey to the API settings first (a Google Cloud key with the Places API (New) turned on).");

        var known = (await _db.GooglePlaceLeads.Select(l => l.PlaceId).ToListAsync(ct)).ToHashSet();
        var result = new GoogleDoctorSearchDto { Town = t.Value.Name };
        var now = _now();
        var seen = new HashSet<string>();
        foreach (var (label, query) in PlaceLeadRules.Specialities)
        {
            string? token = null;
            for (var p = 0; p < 3; p++)   // Google gives up to 60 places a search, 20 a page
            {
                result.Searches++;
                var (status, body) = await _fetch.PlacesSearchAsync(PlaceLeadRules.SearchBody(PlaceLeadRules.Query(query, t.Value.Query), token), ct);
                var (ids, next, error) = PlaceLeadRules.ReadSearch(status, body);
                if (error != null)
                {
                    result.Error = error;
                    if (result.Found == 0) return WorkResult<GoogleDoctorSearchDto>.Fail(502, error);
                    break;
                }
                foreach (var id in ids)
                {
                    if (!seen.Add(id)) continue;
                    result.Found++;
                    if (known.Contains(id)) continue;
                    known.Add(id);
                    result.New++;
                    _db.GooglePlaceLeads.Add(new GooglePlaceLead { PlaceId = id, Town = t.Value.Name, Speciality = label, Status = "ToCall", FoundAt = now });
                }
                if (next == null) break;
                token = next;
            }
            if (result.Error != null) break;
        }
        await _db.SaveChangesAsync(ct);
        return WorkResult<GoogleDoctorSearchDto>.Success(result,
            $"{t.Value.Name}: {result.Found} place(s) on Google, {result.New} new to the call list.");
    }

    public async Task<WorkResult<GoogleDoctorLeadDto>> SaveAsync(WebsiteActor actor, string placeId, GoogleDoctorLeadSave save, bool viaClaude, CancellationToken ct = default)
    {
        if (!actor.CanEdit) return WorkResult<GoogleDoctorLeadDto>.Fail(403, "Recording a call needs website.edit.");
        if (!PlaceLeadRules.Statuses.ContainsKey(save.Status ?? string.Empty))
            return WorkResult<GoogleDoctorLeadDto>.Fail(400, $"Status is one of: {string.Join(", ", PlaceLeadRules.Statuses.Keys)}.");
        var note = save.Note?.Trim();
        if (note?.Length > 500) return WorkResult<GoogleDoctorLeadDto>.Fail(400, "Keep the note under 500 characters.");
        if (save.DoctorsAdded is < 0 or > 200) return WorkResult<GoogleDoctorLeadDto>.Fail(400, "Doctors added is a number from 0 to 200.");
        var l = await _db.GooglePlaceLeads.FirstOrDefaultAsync(x => x.PlaceId == placeId, ct);
        if (l == null) return WorkResult<GoogleDoctorLeadDto>.Fail(404, "That place is not on the call list.");
        l.Status = save.Status!;
        l.Note = string.IsNullOrEmpty(note) ? null : note;
        if (save.DoctorsAdded != null) l.DoctorsAdded = save.DoctorsAdded.Value;
        else if (l.Status == "Added" && l.DoctorsAdded == 0) l.DoctorsAdded = 1;
        l.UpdatedByName = viaClaude ? $"{actor.Name} (via Claude)" : actor.Name;
        l.ViaClaude = viaClaude;
        l.UpdatedAt = _now();
        await _db.SaveChangesAsync(ct);
        return WorkResult<GoogleDoctorLeadDto>.Success(Dto(l, null), $"Saved: {PlaceLeadRules.Statuses[l.Status]}.");
    }
}
