using System.Globalization;
using System.Text;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using CMSAPI.Application.Services;
using CMSAPI.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace CMSAPI.Data.Website;

/// <summary>
/// Doctor records → Quality and call lists (MARKETING-11). Reads the sheet as Doctor records shows it, finds what needs
/// a call (RecordQualityRules), makes one call list per area for the person who calls there, and keeps what each call
/// found. A row changes only when someone records that the clinic confirmed it on a call; Doctor Dekho's own doctors are
/// changed where they live. Nothing comes from directories.
/// </summary>
public class DoctorRecordsQualityService : IDoctorRecordsQuality
{
    public const string DocsFolder = "Doctor records";
    private static readonly HashSet<string> Outcomes = new() { "confirmed", "not-reached", "wrong-number", "not-interested" };
    private static readonly HashSet<string> NotToCall = new() { "Archived", "NotListing" };

    private readonly CmsDbContext _db;
    private readonly IDoctorRecordsService _records;
    private readonly IDocsService? _docs;
    private readonly Func<DateTime> _now;

    public DoctorRecordsQualityService(CmsDbContext db, IDoctorRecordsService records, IDocsService? docs = null, Func<DateTime>? now = null)
    {
        _db = db;
        _records = records;
        _docs = docs;
        _now = now ?? (() => DateTime.UtcNow);
    }

    private sealed class Sheet
    {
        public List<DoctorRecordArea> Areas = new();
        public Dictionary<Guid, string> Callers = new();
        public List<(DoctorRecordRowDto Row, RecordQualityRules.Placement Place)> Rows = new();
        public Dictionary<string, RecordQualityRowDto> Out = new();
    }

    private async Task<Sheet> ReadAsync(CancellationToken ct)
    {
        var s = new Sheet { Areas = await _db.DoctorRecordAreas.AsNoTracking().OrderBy(a => a.SortOrder).ThenBy(a => a.Name).ToListAsync(ct) };
        var ids = s.Areas.Where(a => a.CallerUserId != null).Select(a => a.CallerUserId!.Value).Distinct().ToList();
        s.Callers = await _db.CmsUsers.AsNoTracking().Where(u => ids.Contains(u.UserId)).ToDictionaryAsync(u => u.UserId, u => u.FullName, ct);
        var sheet = await _records.ListAsync(ct);
        s.Rows = sheet.Rows.Where(r => r.Source != "Google" && !string.IsNullOrWhiteSpace(r.Name))
            .Select(r => (r, RecordQualityRules.Place(r.Town, r.Pincode, s.Areas))).ToList();

        var pairs = (await _db.DoctorRecordPairs.AsNoTracking().Select(p => new { p.KeyA, p.KeyB }).ToListAsync(ct)).Select(p => (p.KeyA, p.KeyB)).ToHashSet();
        var keys = s.Rows.Select(x => x.Row.Id).ToList();
        var calls = await _db.DoctorRecordCalls.AsNoTracking().Where(c => keys.Contains(c.RowKey)).OrderBy(c => c.At).ToListAsync(ct);
        var callsByRow = calls.GroupBy(c => c.RowKey).ToDictionary(g => g.Key, g => g.ToList());

        foreach (var (r, place) in s.Rows)
        {
            var q = new RecordQualityRowDto
            {
                Id = r.Id, Name = r.Name, Kind = r.Kind, Clinic = r.Clinic, Town = r.Town, Pincode = r.Pincode, Phone = r.Phone, SourceLabel = r.SourceLabel,
                Editable = r.Editable, Area = place.Area?.Name, UpdatedAt = r.UpdatedAt,
                Findings = NotToCall.Contains(r.Status) ? new() : RecordQualityRules.RowFindings(r, place),
            };
            if (callsByRow.TryGetValue(r.Id, out var cs))
            {
                var last = cs[^1];
                q.LastCall = last.Outcome;
                q.LastCallAt = last.At;
                q.NotReached = cs.AsEnumerable().Reverse().TakeWhile(c => c.Outcome != "confirmed").Count(c => c.Outcome is "not-reached" or "wrong-number");
            }
            s.Out[r.Id] = q;
        }

        // Numbers on many rows with different names: a shared line, not the clinic's own.
        foreach (var g in s.Rows.Where(x => RecordQualityRules.Digits10(x.Row.Phone) != null).GroupBy(x => RecordQualityRules.Digits10(x.Row.Phone)))
        {
            var names = g.Select(x => RecordQualityRules.NameKey(x.Row.Name)).Distinct().Count();
            if (g.Count() < RecordQualityRules.SharedPhoneRows || names < RecordQualityRules.SharedPhoneRows) continue;
            foreach (var x in g.Where(x => !NotToCall.Contains(x.Row.Status)))
                s.Out[x.Row.Id].Findings.Add(new RecordFindingDto
                {
                    Kind = "shared-phone", Text = $"The same phone is on {g.Count()} rows with different names.", Question = "Ask for the doctor's own clinic number.",
                });
        }
        return s;
    }

    private static List<(DoctorRecordRowDto A, DoctorRecordRowDto B, string Why)> Pairs(Sheet s, ISet<(string, string)> different) =>
        RecordQualityRules.Duplicates(s.Rows.Where(x => !NotToCall.Contains(x.Row.Status)).ToList(), different);

    private async Task<HashSet<(string, string)>> DifferentAsync(CancellationToken ct) =>
        (await _db.DoctorRecordPairs.AsNoTracking().Select(p => new { p.KeyA, p.KeyB }).ToListAsync(ct)).Select(p => (p.KeyA, p.KeyB)).ToHashSet();

    private bool ToCall(RecordQualityRowDto q)
    {
        if (q.Findings.Count == 0 || string.IsNullOrWhiteSpace(q.Phone) || q.Findings.Any(f => f.Kind == "bad-phone")) return false;
        if (q.NotReached >= RecordQualityRules.NotReachedLimit || q.LastCall == "not-interested") return false;
        return !(q.LastCall == "confirmed" && q.LastCallAt is { } at && _now() - at < RecordQualityRules.ConfirmedFor);
    }

    private async Task<Sheet> CheckedAsync(CancellationToken ct)
    {
        var s = await ReadAsync(ct);
        foreach (var (a, b, why) in Pairs(s, await DifferentAsync(ct)))
        {
            s.Out[a.Id].Findings.Insert(0, new RecordFindingDto { Kind = "duplicate", Text = $"{why} as {b.Name} ({b.SourceLabel}).", Question = $"Is this the same as {b.Name}{(b.Phone != null ? $", {b.Phone}" : "")}?" });
            s.Out[b.Id].Findings.Insert(0, new RecordFindingDto { Kind = "duplicate", Text = $"{why} as {a.Name} ({a.SourceLabel}).", Question = $"Is this the same as {a.Name}{(a.Phone != null ? $", {a.Phone}" : "")}?" });
        }
        return s;
    }

    private static RecordAreaDto AreaDto(DoctorRecordArea a, Sheet s, Func<RecordQualityRowDto, bool> toCall)
    {
        var mine = s.Out.Values.Where(q => q.Area == a.Name).ToList();
        return new RecordAreaDto
        {
            AreaId = a.AreaId, Name = a.Name, State = a.State, Spellings = RecordQualityRules.List(a.Spellings), Places = RecordQualityRules.List(a.Places),
            PinPrefixes = RecordQualityRules.List(a.PinPrefixes), IsRestOfState = a.IsRestOfState, CallerUserId = a.CallerUserId,
            Caller = a.CallerUserId is { } c ? s.Callers.GetValueOrDefault(c) : null,
            Rows = mine.Count, WithFindings = mine.Count(q => q.Findings.Count > 0), ToCall = mine.Count(toCall),
        };
    }

    public async Task<RecordQualityDto> QualityAsync(string? area, CancellationToken ct = default)
    {
        var s = await CheckedAsync(ct);
        var different = await DifferentAsync(ct);
        var d = new RecordQualityDto
        {
            Areas = s.Areas.Select(a => AreaDto(a, s, ToCall)).ToList(),
            Rows = s.Out.Count, WithFindings = s.Out.Values.Count(q => q.Findings.Count > 0),
            ByKind = s.Out.Values.SelectMany(q => q.Findings).GroupBy(f => f.Kind).ToDictionary(g => g.Key, g => g.Count()),
            NoArea = s.Out.Values.Count(q => q.Area == null),
        };
        d.Duplicates = Pairs(s, different).Where(p => area == null || s.Out[p.A.Id].Area == area || s.Out[p.B.Id].Area == area)
            .Select(p => new RecordPairDto { A = s.Out[p.A.Id], B = s.Out[p.B.Id], Why = p.Why }).Take(100).ToList();
        d.Spellings = s.Rows.Where(x => x.Place.Spelling != null && x.Place.Canonical != null && !string.Equals(x.Place.Spelling, x.Place.Canonical, StringComparison.OrdinalIgnoreCase)
                                        && (area == null || x.Place.Area!.Name == area))
            .GroupBy(x => (Area: x.Place.Area!.Name, Town: x.Place.Canonical!, Written: x.Place.Spelling!.Trim()))
            .Select(g => new RecordSpellingDto { Area = g.Key.Area, Town = g.Key.Town, Written = g.Key.Written, Rows = g.Count(), Fixable = g.Count(x => x.Row.Editable) })
            .OrderByDescending(x => x.Rows).ToList();
        d.Findings = s.Out.Values.Where(q => q.Findings.Count > 0 && (area == null || q.Area == area))
            .OrderByDescending(q => q.UpdatedAt ?? DateTime.MinValue).Take(500).ToList();
        return d;
    }

    public async Task<WorkResult<RecordCallListDto>> CallListAsync(string area, CancellationToken ct = default)
    {
        var s = await CheckedAsync(ct);
        var a = s.Areas.FirstOrDefault(x => string.Equals(x.Name, area?.Trim(), StringComparison.OrdinalIgnoreCase));
        if (a == null) return WorkResult<RecordCallListDto>.Fail(404, $"No area called \"{area}\". Areas: {string.Join(", ", s.Areas.Select(x => x.Name))}.");
        var mine = s.Out.Values.Where(q => q.Area == a.Name).ToList();
        return WorkResult<RecordCallListDto>.Success(new RecordCallListDto
        {
            Area = a.Name, Caller = a.CallerUserId is { } c ? s.Callers.GetValueOrDefault(c) : null,
            Rows = mine.Where(ToCall).OrderByDescending(q => q.UpdatedAt ?? DateTime.MinValue).ToList(),
            NoPhone = mine.Count(q => q.Findings.Count > 0 && string.IsNullOrWhiteSpace(q.Phone)),
        });
    }

    public async Task<WorkResult<RecordQualityRowDto>> LogCallAsync(WebsiteActor actor, string rowKey, RecordCallRequest req, CancellationToken ct = default)
    {
        if (!actor.CanEdit) return WorkResult<RecordQualityRowDto>.Fail(403, "Logging calls needs website.edit.");
        var outcome = (req.Outcome ?? "").Trim().ToLowerInvariant();
        if (!Outcomes.Contains(outcome)) return WorkResult<RecordQualityRowDto>.Fail(400, "Say how the call went: confirmed, not-reached, wrong-number or not-interested.");
        var key = (rowKey ?? "").Trim();
        var s = await ReadAsync(ct);
        if (!s.Out.ContainsKey(key)) return WorkResult<RecordQualityRowDto>.Fail(404, "That row is not in the sheet any more.");

        var changes = new[] { req.Town, req.Pincode, req.Phone, req.Qualifications, req.Speciality, req.Address }.Any(v => !string.IsNullOrWhiteSpace(v));
        if (changes)
        {
            if (outcome != "confirmed") return WorkResult<RecordQualityRowDto>.Fail(400, "Only details the clinic confirmed on the call can be saved: choose \"confirmed\".");
            if (!key.StartsWith("rec:") || !Guid.TryParse(key[4..], out var id))
                return WorkResult<RecordQualityRowDto>.Fail(400, "This is a Doctor Dekho doctor: change the details in Unclaimed doctors or 1HMS. The call is still logged if you send it without changes.");
            var row = await _db.DoctorRecords.AsNoTracking().FirstOrDefaultAsync(r => r.RecordId == id, ct);
            if (row == null) return WorkResult<RecordQualityRowDto>.Fail(404, "That row is not in the sheet any more.");
            static string? Or(string? v, string? old) => string.IsNullOrWhiteSpace(v) ? old : v.Trim();
            var save = new DoctorRecordSave
            {
                Kind = row.Kind, Name = row.Name, Clinic = row.Clinic, PlaceId = row.PlaceId,
                Qualifications = Or(req.Qualifications, row.Qualifications), Speciality = Or(req.Speciality, row.Speciality), Address = Or(req.Address, row.Address),
                Town = Or(req.Town, row.Town), Pincode = Or(req.Pincode, row.Pincode), Phone = Or(req.Phone, row.Phone),
                Status = "Confirmed", Note = row.Note,
            };
            var saved = await _records.SaveAsync(actor, id, save, actor.Automatic, ct);
            if (!saved.Ok) return WorkResult<RecordQualityRowDto>.Fail(saved.Status, saved.Message ?? "The row could not be saved.");
        }
        _db.DoctorRecordCalls.Add(new DoctorRecordCall
        {
            CallId = Guid.NewGuid(), RowKey = key, Outcome = outcome, Note = DoctorRecordRules.Clean(req.Note, 1000),
            ByUserId = actor.UserId == Guid.Empty ? null : actor.UserId, ByName = actor.Name, At = _now(),
        });
        await _db.SaveChangesAsync(ct);
        var after = await CheckedAsync(ct);
        return WorkResult<RecordQualityRowDto>.Success(after.Out[key], outcome switch
        {
            "confirmed" => changes ? "Saved: confirmed by the clinic on a call." : "Call logged: the details are right.",
            "not-reached" => "Call logged: not reached. After two tries the row leaves the call list.",
            "wrong-number" => "Call logged: wrong number.",
            _ => "Call logged: not interested; the row leaves the call list.",
        });
    }

    public async Task<WorkResult<bool>> PairAsync(WebsiteActor actor, RecordPairRequest req, CancellationToken ct = default)
    {
        if (!actor.CanEdit) return WorkResult<bool>.Fail(403, "This needs website.edit.");
        var (a, b) = RecordQualityRules.PairKey((req.KeyA ?? "").Trim(), (req.KeyB ?? "").Trim());
        if (a.Length == 0 || b.Length == 0 || a == b) return WorkResult<bool>.Fail(400, "Give the two rows.");
        if (req.Decision == "different")
        {
            if (!await _db.DoctorRecordPairs.AnyAsync(p => p.KeyA == a && p.KeyB == b, ct))
                _db.DoctorRecordPairs.Add(new DoctorRecordPair { KeyA = a, KeyB = b, ByName = actor.Name, At = _now() });
            await _db.SaveChangesAsync(ct);
            return WorkResult<bool>.Success(true, "Kept as two different rows; the check won't show them together again.");
        }
        if (req.Decision != "same" || (req.Keep != a && req.Keep != b)) return WorkResult<bool>.Fail(400, "Say different, or same with the row to keep.");
        var drop = req.Keep == a ? b : a;
        if (!drop.StartsWith("rec:") || !Guid.TryParse(drop[4..], out var id))
            return WorkResult<bool>.Fail(400, "The row to drop is a Doctor Dekho doctor: keep that one, or merge it in Unclaimed doctors.");
        var row = await _db.DoctorRecords.FirstOrDefaultAsync(r => r.RecordId == id, ct);
        if (row == null) return WorkResult<bool>.Fail(404, "That row is not in the sheet any more.");
        var sheet = await ReadAsync(ct);
        var keepName = sheet.Out.GetValueOrDefault(req.Keep!)?.Name ?? "the other row";
        row.Status = "Archived";
        row.Note = DoctorRecordRules.Clean($"Same as {keepName} ({actor.Name}, {_now().AddHours(5.5):d MMM yyyy}). {row.Note}", 1000);
        row.UpdatedByName = actor.Name;
        row.UpdatedAt = _now();
        await _db.SaveChangesAsync(ct);
        return WorkResult<bool>.Success(true, $"Kept {keepName}; the other row is archived with a note.");
    }

    public async Task<WorkResult<int>> FixSpellingAsync(WebsiteActor actor, RecordSpellingRequest req, CancellationToken ct = default)
    {
        if (!actor.CanEdit) return WorkResult<int>.Fail(403, "This needs website.edit.");
        var areas = await _db.DoctorRecordAreas.AsNoTracking().ToListAsync(ct);
        var written = (req.Written ?? "").Trim();
        var place = RecordQualityRules.Place(written, null, areas);
        if (place.Area == null || place.Canonical == null || !string.Equals(place.Area.Name, req.Area, StringComparison.OrdinalIgnoreCase))
            return WorkResult<int>.Fail(400, $"\"{written}\" is not a spelling the CMS knows for {req.Area}.");
        var rows = await _db.DoctorRecords.Where(r => r.Town != null && r.Town.Trim() == written).ToListAsync(ct);
        foreach (var r in rows)
        {
            r.Town = place.Canonical;
            r.UpdatedByName = actor.Name;
            r.UpdatedAt = _now();
        }
        await _db.SaveChangesAsync(ct);
        return WorkResult<int>.Success(rows.Count, $"{rows.Count} row{(rows.Count == 1 ? "" : "s")} now say {place.Canonical}. Doctor Dekho's own doctors are changed where they live.");
    }

    public async Task<WorkResult<RecordAreaDto>> SaveAreaAsync(WebsiteActor actor, Guid areaId, RecordAreaSave save, CancellationToken ct = default)
    {
        if (!actor.CanEdit) return WorkResult<RecordAreaDto>.Fail(403, "This needs website.edit.");
        var a = await _db.DoctorRecordAreas.FirstOrDefaultAsync(x => x.AreaId == areaId, ct);
        if (a == null) return WorkResult<RecordAreaDto>.Fail(404, "That area is not there any more.");
        static string? Csv(List<string>? xs, int max) => xs == null ? null : DoctorRecordRules.Clean(string.Join(", ", xs.Select(x => x.Trim()).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)), max);
        if (save.Name != null)
        {
            var n = DoctorRecordRules.Clean(save.Name, 80);
            if (n == null) return WorkResult<RecordAreaDto>.Fail(400, "Give the area a name.");
            if (await _db.DoctorRecordAreas.AnyAsync(x => x.AreaId != areaId && x.Name == n, ct)) return WorkResult<RecordAreaDto>.Fail(409, $"{n} is already an area.");
            a.Name = n;
        }
        if (save.PinPrefixes != null)
        {
            var bad = save.PinPrefixes.Select(p => p.Trim()).Where(p => p.Length > 0 && (p.Length is < 2 or > 6 || !p.All(char.IsDigit))).ToList();
            if (bad.Count > 0) return WorkResult<RecordAreaDto>.Fail(400, $"PIN code starts are two to six digits: {string.Join(", ", bad)}.");
            a.PinPrefixes = Csv(save.PinPrefixes, 200) ?? a.PinPrefixes;
        }
        if (save.Spellings != null) a.Spellings = Csv(save.Spellings, 400);
        if (save.Places != null) a.Places = Csv(save.Places, 800);
        if (save.ClearCaller) a.CallerUserId = null;
        else if (save.CallerUserId is { } u)
        {
            if (!await _db.CmsUsers.AnyAsync(x => x.UserId == u, ct)) return WorkResult<RecordAreaDto>.Fail(400, "That person is not a CMS user.");
            a.CallerUserId = u;
        }
        a.UpdatedByName = actor.Name;
        a.UpdatedAt = _now();
        await _db.SaveChangesAsync(ct);
        var s = await CheckedAsync(ct);
        return WorkResult<RecordAreaDto>.Success(AreaDto(s.Areas.First(x => x.AreaId == areaId), s, ToCall), "Saved.");
    }

    public async Task<WorkResult<List<string>>> SaveCallListsAsync(DocsActor actor, CancellationToken ct = default)
    {
        if (_docs == null) return WorkResult<List<string>>.Fail(503, "Docs are not set up on this server.");
        if (!actor.CanEdit) return WorkResult<List<string>>.Fail(403, "Saving to Docs needs docs.edit.");
        var today = DateOnly.FromDateTime(_now().AddHours(5.5));
        var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        var folders = await _docs.GetFoldersAsync(actor);
        var folder = folders.FirstOrDefault(f => string.Equals(f.Name, DocsFolder, StringComparison.OrdinalIgnoreCase));
        if (folder == null)
        {
            var made = await _docs.CreateFolderAsync(actor, new SaveDocFolderRequest { Name = DocsFolder });
            if (!made.Ok || made.Data == null) return WorkResult<List<string>>.Fail(made.Status, made.Message ?? "The Docs folder could not be made.");
            folder = made.Data;
        }
        var here = await _docs.ListAsync(actor, folder.FolderId, null);
        var saved = new List<string>();
        foreach (var a in await _db.DoctorRecordAreas.AsNoTracking().OrderBy(x => x.SortOrder).ToListAsync(ct))
        {
            var list = await CallListAsync(a.Name, ct);
            if (!list.Ok || list.Data == null || list.Data.Rows.Count == 0) continue;
            var name = $"Call list: {a.Name}, week of {monday.ToString("d MMM yyyy", CultureInfo.InvariantCulture)}";
            var page = PageMarkdown.ToPage(RecordCallListText.Markdown(list.Data, monday));
            var content = new SaveDocPageRequest { Content = page.ToJsonString(), ContentText = PageMarkdown.PlainText(page) };
            var same = here.Ok ? here.Data?.FirstOrDefault(d => d.Kind == "Page" && string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase)) : null;
            Guid docId;
            if (same != null) docId = same.DocumentId;
            else
            {
                var made = await _docs.CreatePageAsync(actor, new CreateDocPageRequest { Name = name, FolderId = folder.FolderId });
                if (!made.Ok || made.Data == null) return WorkResult<List<string>>.Fail(made.Status, made.Message ?? "A page could not be made.");
                docId = made.Data.DocumentId;
            }
            var w = await _docs.SavePageAsync(actor, docId, content);
            if (!w.Ok) return WorkResult<List<string>>.Fail(w.Status, w.Message ?? "A page could not be saved.");
            saved.Add(name);
        }
        return WorkResult<List<string>>.Success(saved, saved.Count == 0 ? "No area has anyone to call this week." : $"Saved {saved.Count} call list{(saved.Count == 1 ? "" : "s")} in Docs → {DocsFolder}.");
    }
}
