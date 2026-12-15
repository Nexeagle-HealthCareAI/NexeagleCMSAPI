using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using CMSAPI.Application.Services;
using CMSAPI.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace CMSAPI.Data.Website;

/// <summary>
/// Doctor Dekho → Doctor records (script 55). Rules in DoctorRecordRules. The sheet reads Doctor Dekho's doctors from
/// DoctorPresence (refreshed daily from the site's feed), the team's own rows from DoctorRecords and the Google call
/// list from GooglePlaceLeads, where only the place ID is kept. A Google place that the team has typed in as a row is
/// shown once, as that row.
/// </summary>
public class DoctorRecordsService : IDoctorRecordsService
{
    private readonly CmsDbContext _db;
    private readonly IWebsiteFetcher _fetch;
    private readonly Func<DateTime> _now;

    public DoctorRecordsService(CmsDbContext db, IWebsiteFetcher fetch) : this(db, fetch, () => DateTime.UtcNow) { }

    internal DoctorRecordsService(CmsDbContext db, IWebsiteFetcher fetch, Func<DateTime> now)
    {
        _db = db;
        _fetch = fetch;
        _now = now;
    }

    private static string Base => WebsiteRules.DefaultBase("doctordekho");

    public async Task<DoctorRecordsDto> ListAsync(CancellationToken ct = default)
    {
        var rows = new List<DoctorRecordRowDto>();

        foreach (var p in await _db.DoctorPresence.AsNoTracking().Where(p => p.Listed).ToListAsync(ct))
        {
            var unclaimed = p.Kind == "unclaimed";
            rows.Add(new DoctorRecordRowDto
            {
                Id = $"dd:{p.DoctorKey}", Source = unclaimed ? "Unclaimed" : "DoctorDekho", Name = p.Name, Qualifications = p.Qualifications,
                Speciality = p.Specialty, Clinic = p.Clinic, Address = p.Address, Town = DoctorRecordRules.Town(p.City), Pincode = p.Pincode,
                Phone = DoctorRecordRules.Phone(p.Phone).Phone ?? p.Phone, Gaps = DoctorRecordRules.Gaps(p.Gaps),
                Status = "Added", StatusLabel = unclaimed ? "Unclaimed on Doctor Dekho" : "On Doctor Dekho",
                PageUrl = $"{Base}/doctors/{p.Slug}", Editable = false, UpdatedAt = p.UpdatedAt,
            });
        }

        var records = await _db.DoctorRecords.AsNoTracking().ToListAsync(ct);
        rows.AddRange(records.Select(Row));

        var typedIn = records.Where(r => r.PlaceId != null).Select(r => r.PlaceId!).ToHashSet();
        foreach (var l in await _db.GooglePlaceLeads.AsNoTracking().ToListAsync(ct))
        {
            if (typedIn.Contains(l.PlaceId)) continue;
            rows.Add(new DoctorRecordRowDto
            {
                Id = $"g:{l.PlaceId}", Source = "Google", Kind = l.Speciality == "Hospital" ? "Hospital" : "Doctor", Speciality = l.Speciality,
                Town = DoctorRecordRules.Town(l.Town), PlaceId = l.PlaceId, Note = l.Note, Status = l.Status,
                StatusLabel = PlaceLeadRules.Statuses.TryGetValue(l.Status, out var s) ? s : l.Status,
                Editable = false, UpdatedByName = l.UpdatedByName, UpdatedAt = l.UpdatedAt ?? l.FoundAt,
            });
        }

        foreach (var r in rows) r.SourceLabel = DoctorRecordRules.Sources.TryGetValue(r.Source, out var label) ? label : r.Source;
        var counts = rows.GroupBy(r => r.Source).ToDictionary(g => g.Key, g => g.Count());
        counts["All"] = rows.Count;
        return new DoctorRecordsDto
        {
            Rows = DoctorRecordRules.Sort(rows), Counts = counts, PlacesConfigured = _fetch.PlacesConfigured,
            Statuses = DoctorRecordRules.Statuses.ToDictionary(k => k.Key, k => k.Value),
            Sources = DoctorRecordRules.Sources.ToDictionary(k => k.Key, k => k.Value),
        };
    }

    public async Task<WorkResult<DoctorRecordRowDto>> SaveAsync(WebsiteActor actor, Guid? id, DoctorRecordSave save, bool viaClaude, CancellationToken ct = default)
    {
        if (!actor.CanEdit) return WorkResult<DoctorRecordRowDto>.Fail(403, "Changing doctor records needs website.edit.");
        var (clean, error) = DoctorRecordRules.Check(save);
        if (clean == null) return WorkResult<DoctorRecordRowDto>.Fail(400, error!);
        var now = _now();

        DoctorRecord? r;
        if (id is Guid g)
        {
            r = await _db.DoctorRecords.FirstOrDefaultAsync(x => x.RecordId == g, ct);
            if (r == null) return WorkResult<DoctorRecordRowDto>.Fail(404, "That row is not in the sheet any more.");
        }
        else
        {
            var key = DoctorRecordRules.SameKey(clean.Name, clean.Phone, clean.Clinic, clean.Town);
            var existing = await SameAsync(ct);
            if (existing.Contains(key)) return WorkResult<DoctorRecordRowDto>.Fail(409, $"{clean.Name} is already in the sheet.");
            if (clean.PlaceId != null && !await _db.GooglePlaceLeads.AnyAsync(l => l.PlaceId == clean.PlaceId, ct))
                return WorkResult<DoctorRecordRowDto>.Fail(400, "That Google place is not on the call list.");
            r = new DoctorRecord
            {
                RecordId = Guid.NewGuid(), Source = clean.PlaceId != null ? "Call" : "Manual", CreatedByName = actor.Name, CreatedAt = now, ViaClaude = viaClaude,
            };
            _db.DoctorRecords.Add(r);
        }

        Apply(r, clean);
        r.UpdatedByName = actor.Name;
        r.UpdatedAt = now;
        if (viaClaude) r.ViaClaude = true;
        await _db.SaveChangesAsync(ct);
        return WorkResult<DoctorRecordRowDto>.Success(Row(r), id == null ? $"Added {r.Name} to the sheet." : $"Saved {r.Name}.");
    }

    public async Task<WorkResult<DoctorRecordImportDto>> ImportAsync(WebsiteActor actor, List<DoctorRecordSave> rows, bool viaClaude, CancellationToken ct = default)
    {
        if (!actor.CanEdit) return WorkResult<DoctorRecordImportDto>.Fail(403, "Importing needs website.edit.");
        if (rows.Count == 0) return WorkResult<DoctorRecordImportDto>.Fail(400, "There are no rows to import.");
        if (rows.Count > DoctorRecordRules.MaxImport) return WorkResult<DoctorRecordImportDto>.Fail(400, $"Import up to {DoctorRecordRules.MaxImport} rows at a time.");

        var result = new DoctorRecordImportDto();
        var known = await SameAsync(ct);
        var now = _now();
        for (var i = 0; i < rows.Count; i++)
        {
            var (clean, error) = DoctorRecordRules.Check(rows[i]);
            if (clean == null) { if (result.Problems.Count < 20) result.Problems.Add($"Row {i + 2}: {error}"); continue; }
            if (!known.Add(DoctorRecordRules.SameKey(clean.Name, clean.Phone, clean.Clinic, clean.Town))) { result.Same++; continue; }
            clean.PlaceId = null;   // a spreadsheet row never claims a Google place
            var r = new DoctorRecord
            {
                RecordId = Guid.NewGuid(), Source = "Import", CreatedByName = actor.Name, CreatedAt = now, UpdatedByName = actor.Name, UpdatedAt = now, ViaClaude = viaClaude,
            };
            Apply(r, clean);
            _db.DoctorRecords.Add(r);
            result.Added++;
        }
        await _db.SaveChangesAsync(ct);
        var problems = rows.Count - result.Added - result.Same;
        return WorkResult<DoctorRecordImportDto>.Success(result,
            $"Added {result.Added} row(s)" + (result.Same > 0 ? $", {result.Same} already in the sheet" : string.Empty) + (problems > 0 ? $", {problems} with a problem" : string.Empty) + ".");
    }

    /// <summary>The same-doctor keys of every row already in the sheet (Doctor Dekho's doctors and the team's rows).</summary>
    private async Task<HashSet<string>> SameAsync(CancellationToken ct)
    {
        var keys = new HashSet<string>();
        foreach (var p in await _db.DoctorPresence.AsNoTracking().Where(p => p.Listed).Select(p => new { p.Name, p.Phone, p.Clinic, p.City }).ToListAsync(ct))
            keys.Add(DoctorRecordRules.SameKey(p.Name, p.Phone, p.Clinic, p.City));
        foreach (var r in await _db.DoctorRecords.AsNoTracking().Select(r => new { r.Name, r.Phone, r.Clinic, r.Town }).ToListAsync(ct))
            keys.Add(DoctorRecordRules.SameKey(r.Name, r.Phone, r.Clinic, r.Town));
        return keys;
    }

    private static void Apply(DoctorRecord r, DoctorRecordSave s)
    {
        r.Kind = s.Kind ?? "Doctor";
        r.Name = s.Name!;
        r.Qualifications = s.Qualifications; r.Speciality = s.Speciality; r.Clinic = s.Clinic; r.Address = s.Address;
        r.Town = s.Town; r.Pincode = s.Pincode; r.Phone = s.Phone; r.Status = s.Status ?? "Confirmed"; r.Note = s.Note;
        if (s.PlaceId != null) r.PlaceId = s.PlaceId;
    }

    private static DoctorRecordRowDto Row(DoctorRecord r) => new()
    {
        Id = $"rec:{r.RecordId}", Source = r.Source, SourceLabel = DoctorRecordRules.Sources.TryGetValue(r.Source, out var sl) ? sl : r.Source,
        Kind = r.Kind, Name = r.Name, Qualifications = r.Qualifications, Speciality = r.Speciality, Clinic = r.Clinic, Address = r.Address,
        Town = r.Town, Pincode = r.Pincode, Phone = r.Phone, Status = r.Status,
        StatusLabel = DoctorRecordRules.Statuses.TryGetValue(r.Status, out var st) ? st : r.Status,
        Note = r.Note, PlaceId = r.PlaceId, Editable = true, UpdatedByName = r.UpdatedByName, UpdatedAt = r.UpdatedAt,
    };
}
