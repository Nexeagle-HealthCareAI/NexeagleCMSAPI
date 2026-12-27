#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using CMSAPI.Application.Services;
using CMSAPI.Data;
using CMSAPI.Data.Website;
using CMSAPI.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;

// Doctor records → Quality and call lists (MARKETING-11): areas, duplicates, spellings, PIN codes, missing details,
// the call list per area, and what a call can change.
public class RecordQualityTests
{
    private readonly DateTime _now = new(2027, 1, 4, 5, 0, 0, DateTimeKind.Utc);

    private static List<DoctorRecordArea> Areas() => new()
    {
        new() { AreaId = Guid.NewGuid(), Name = "Purnia", State = "Bihar", Spellings = "Purnea, Purniya", Places = "Banmankhi, Kasba", PinPrefixes = "8542,8543", SortOrder = 1 },
        new() { AreaId = Guid.NewGuid(), Name = "Kishanganj", State = "Bihar", Spellings = "Kisanganj", Places = "Bahadurganj, Thakurganj", PinPrefixes = "8551", SortOrder = 2 },
        new() { AreaId = Guid.NewGuid(), Name = "Araria", State = "Bihar", Places = "Forbesganj, Jokihat", PinPrefixes = "8543", SortOrder = 4 },
        new() { AreaId = Guid.NewGuid(), Name = "Uttar Dinajpur", State = "West Bengal", Spellings = "North Dinajpur", Places = "Raiganj, Islampur, Dalkhola", PinPrefixes = "733", SortOrder = 6 },
        new() { AreaId = Guid.NewGuid(), Name = "West Bengal (other towns)", State = "West Bengal", PinPrefixes = "70,71,72,73,74", IsRestOfState = true, SortOrder = 8 },
    };

    [Theory]
    [InlineData("Purnia", null, "Purnia", null)]
    [InlineData("purnea", null, "Purnia", "Purnia")]          // a known spelling
    [InlineData("Kishangunj", null, "Kishanganj", "Kishanganj")]  // one letter off
    [InlineData("Raiganj", null, "Uttar Dinajpur", null)]     // a town inside the area
    [InlineData("Islampur", null, "Uttar Dinajpur", null)]
    [InlineData(null, "855107", "Kishanganj", null)]          // by PIN code
    [InlineData("Siliguri", "734001", "West Bengal (other towns)", null)]
    [InlineData("Patna", "800001", null, null)]
    public void Rows_are_placed_by_town_spelling_inside_town_or_PIN(string? town, string? pin, string? area, string? canonical)
    {
        var p = RecordQualityRules.Place(town, pin, Areas());
        Assert.Equal(area, p.Area?.Name);
        Assert.Equal(canonical, p.Canonical);
    }

    [Theory]
    [InlineData("Dr. Shamim Alam", "Shamim Alam", true)]
    [InlineData("Dr S Alam", "Dr Shamim Alam", true)]
    [InlineData("Dr Shamim Alaam", "Dr Shamim Alam", true)]
    [InlineData("Dr Shamim Alam", "Dr Nadeem Alam", false)]
    [InlineData("Dr A Khan", "Dr B Khan", false)]
    public void Names_match_through_titles_slips_and_initials(string a, string b, bool same) => Assert.Equal(same, RecordQualityRules.SameName(a, b));

    private static DoctorRecordRowDto Row(string id, string name, string? town, string? pin = null, string? phone = "98765 43210", string kind = "Doctor",
        string? degree = "MBBS", string? spec = "General", string? address = "Line Bazar") => new()
    {
        Id = id, Name = name, Town = town, Pincode = pin, Phone = phone, Kind = kind, Qualifications = degree, Speciality = spec, Address = address,
        Source = "Manual", SourceLabel = "Added by hand", Status = "ToCheck", Editable = id.StartsWith("rec:"),
    };

    [Fact]
    public void Row_findings_cover_PIN_phone_and_missing_details_with_a_question_each()
    {
        var areas = Areas();
        var r = Row("rec:1", "Dr Rehan", "Kishanganj", pin: "854301", phone: "12345", degree: null, spec: null, address: null);
        var f = RecordQualityRules.RowFindings(r, RecordQualityRules.Place(r.Town, r.Pincode, areas));
        Assert.Equal(new[] { "pin-area", "bad-phone", "no-degree", "no-speciality", "no-address" }, f.Select(x => x.Kind).ToArray());
        Assert.All(f, x => Assert.False(string.IsNullOrWhiteSpace(x.Question)));
        var h = Row("rec:2", "City Care Hospital", "Purnea", pin: "85430", kind: "Hospital", degree: null, spec: null);
        var hf = RecordQualityRules.RowFindings(h, RecordQualityRules.Place(h.Town, h.Pincode, areas));
        Assert.Equal(new[] { "spelling", "pin-format" }, hf.Select(x => x.Kind).ToArray());   // a hospital needs no degree
    }

    [Fact]
    public void Duplicates_by_phone_or_near_name_in_an_area_and_not_after_a_person_said_different()
    {
        var areas = Areas();
        var rows = new[]
        {
            Row("rec:a", "Dr Shamim Alam", "Purnia", phone: "98765 43210"),
            Row("dd:b", "Dr. S. Alam", "Purnea", phone: "91234 56789"),
            Row("rec:c", "Dr Nadeem", "Kishanganj", phone: "+91 98765-43210"),
            Row("rec:d", "Dr Nadeem Akhtar", "Raiganj", phone: "90000 00001"),
        }.Select(r => (r, RecordQualityRules.Place(r.Town, r.Pincode, areas))).ToList();
        var pairs = RecordQualityRules.Duplicates(rows, new HashSet<(string, string)>());
        Assert.Contains(pairs, p => p.A.Id == "dd:b" && p.B.Id == "rec:a" && p.Why.Contains("same area"));
        Assert.Contains(pairs, p => (p.A.Id, p.B.Id) == ("rec:a", "rec:c") && p.Why == "Same phone");
        Assert.Equal(2, pairs.Count);
        var after = RecordQualityRules.Duplicates(rows, new HashSet<(string, string)> { RecordQualityRules.PairKey("rec:a", "rec:c") });
        Assert.Single(after);
    }

    [Fact]
    public void Doctors_sharing_their_clinic_line_are_not_duplicates()
    {
        var areas = Areas();
        DoctorRecordRowDto At(string id, string name, string clinic) { var r = Row(id, name, "Purnia", phone: "98765 43210"); r.Clinic = clinic; return r; }
        var rows = new[] { At("dd:1", "Dr Saurabh Kumar", "Sanjivani Clinic"), At("dd:2", "Dr Payal Anand", "Sanjivani Clinic") }
            .Select(r => (r, RecordQualityRules.Place(r.Town, r.Pincode, areas))).ToList();
        Assert.Empty(RecordQualityRules.Duplicates(rows, new HashSet<(string, string)>()));

        var same = new[] { At("dd:1", "Dr Saurabh Kumar", "Sanjivani Clinic"), At("rec:2", "Dr. Saurabh Kumar", "Sanjivani Clinic") }
            .Select(r => (r, RecordQualityRules.Place(r.Town, r.Pincode, areas))).ToList();
        Assert.Equal("Same phone and a similar name", Assert.Single(RecordQualityRules.Duplicates(same, new HashSet<(string, string)>())).Why);
    }

    private async Task<(CmsDbContext Db, DoctorRecordsQualityService Svc, WebsiteActor Actor, List<DoctorRecordArea> Areas)> World()
    {
        var db = new CmsDbContext(new DbContextOptionsBuilder<CmsDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var areas = Areas();
        var caller = new CmsUser { UserId = Guid.NewGuid(), FullName = "Md Aquib", Email = "a@x.in" };
        db.CmsUsers.Add(caller);
        areas[1].CallerUserId = caller.UserId;
        db.DoctorRecordAreas.AddRange(areas);
        await db.SaveChangesAsync();
        var records = new DoctorRecordsService(db, new Mock<IWebsiteFetcher>().Object);
        return (db, new DoctorRecordsQualityService(db, records, null, () => _now), new WebsiteActor { UserId = Guid.NewGuid(), Name = "Alisha", CanEdit = true }, areas);
    }

    private static DoctorRecord Rec(string name, string? town, string? pin, string? phone, string? degree = "MBBS", string? spec = "General", string? address = "Main Road") => new()
    {
        RecordId = Guid.NewGuid(), Name = name, Town = town, Pincode = pin, Phone = phone, Qualifications = degree, Speciality = spec, Address = address,
        Source = "Manual", Status = "ToCheck", CreatedByName = "x", CreatedAt = DateTime.UtcNow, UpdatedByName = "x", UpdatedAt = DateTime.UtcNow,
    };

    [Fact]
    public async Task Call_lists_per_area_logging_calls_and_what_a_call_may_change()
    {
        var (db, svc, actor, _) = await World();
        var gap = Rec("Dr Rehan", "Kisanganj", "855107", "98765 43210", degree: null);
        var fine = Rec("Dr Imran", "Kishanganj", "855107", "98765 11111");
        var nophone = Rec("Dr Zia", "Thakurganj", "855115", null);
        var stranger = Rec("Dr Rao", "Patna", "800001", "98765 22222", address: null);
        db.DoctorRecords.AddRange(gap, fine, nophone, stranger);
        await db.SaveChangesAsync();

        var q = await svc.QualityAsync(null);
        var kg = q.Areas.Single(a => a.Name == "Kishanganj");
        Assert.Equal(3, kg.Rows);
        Assert.Equal(2, kg.WithFindings);
        Assert.Equal(1, kg.ToCall);
        Assert.Equal("Md Aquib", kg.Caller);
        Assert.Equal(1, q.NoArea);
        var spelling = Assert.Single(q.Spellings);
        Assert.Equal(("Kisanganj", "Kishanganj", 1), (spelling.Written, spelling.Town, spelling.Fixable));

        var list = (await svc.CallListAsync("kishanganj")).Data!;
        var row = Assert.Single(list.Rows);
        Assert.Equal($"rec:{gap.RecordId}", row.Id);
        Assert.Contains(row.Findings, f => f.Question.StartsWith("Which degrees"));
        Assert.Equal(1, list.NoPhone);
        Assert.False((await svc.CallListAsync("Patna")).Ok);

        // A detail can be saved only when the clinic confirmed it.
        Assert.False((await svc.LogCallAsync(actor, row.Id, new RecordCallRequest { Outcome = "not-reached", Qualifications = "MBBS" })).Ok);
        Assert.False((await svc.LogCallAsync(actor, row.Id, new RecordCallRequest { Outcome = "maybe" })).Ok);
        var done = await svc.LogCallAsync(actor, row.Id, new RecordCallRequest { Outcome = "confirmed", Qualifications = "MBBS, MD", Town = "Kishanganj", Note = "Spoke to reception" });
        Assert.True(done.Ok, done.Message);
        var saved = await db.DoctorRecords.AsNoTracking().SingleAsync(r => r.RecordId == gap.RecordId);
        Assert.Equal(("MBBS, MD", "Kishanganj", "Confirmed"), (saved.Qualifications, saved.Town, saved.Status));
        Assert.Empty((await svc.CallListAsync("Kishanganj")).Data!.Rows);
        Assert.Equal("confirmed", (await db.DoctorRecordCalls.SingleAsync()).Outcome);
    }

    [Fact]
    public async Task Two_tries_without_reaching_take_a_row_off_the_list_and_Doctor_Dekho_rows_are_not_changed_here()
    {
        var (db, svc, actor, _) = await World();
        var r = Rec("Dr Rehan", "Kishanganj", "855107", "98765 43210", spec: null);
        db.DoctorRecords.Add(r);
        await db.SaveChangesAsync();
        var key = $"rec:{r.RecordId}";
        await svc.LogCallAsync(actor, key, new RecordCallRequest { Outcome = "not-reached" });
        Assert.Single((await svc.CallListAsync("Kishanganj")).Data!.Rows);
        await svc.LogCallAsync(actor, key, new RecordCallRequest { Outcome = "not-reached" });
        Assert.Empty((await svc.CallListAsync("Kishanganj")).Data!.Rows);
        Assert.False((await svc.LogCallAsync(actor, "dd:somebody", new RecordCallRequest { Outcome = "confirmed" })).Ok);   // not in the sheet
        Assert.False((await svc.LogCallAsync(new WebsiteActor { Name = "Viewer" }, key, new RecordCallRequest { Outcome = "confirmed" })).Ok);
    }

    [Fact]
    public async Task Duplicates_kept_apart_or_merged_and_spellings_fixed_in_one_go()
    {
        var (db, svc, actor, _) = await World();
        var a = Rec("Dr Shamim Alam", "Purnia", "854301", "98765 43210");
        var b = Rec("Dr S Alam", "Purnea", "854301", "91234 56789");
        var c = Rec("Dr Imran", "Purnea", "854301", "90000 12345");
        db.DoctorRecords.AddRange(a, b, c);
        await db.SaveChangesAsync();
        var (ka, kb) = ($"rec:{a.RecordId}", $"rec:{b.RecordId}");

        var dup = Assert.Single((await svc.QualityAsync("Purnia")).Duplicates);
        Assert.Contains("Is this the same as", dup.A.Findings[0].Question);
        Assert.True((await svc.PairAsync(actor, new RecordPairRequest { KeyA = kb, KeyB = ka, Decision = "different" })).Ok);
        Assert.Empty((await svc.QualityAsync("Purnia")).Duplicates);

        db.DoctorRecordPairs.RemoveRange(db.DoctorRecordPairs);
        await db.SaveChangesAsync();
        Assert.False((await svc.PairAsync(actor, new RecordPairRequest { KeyA = ka, KeyB = kb, Decision = "same" })).Ok);   // which to keep?
        Assert.True((await svc.PairAsync(actor, new RecordPairRequest { KeyA = ka, KeyB = kb, Decision = "same", Keep = ka })).Ok);
        var dropped = await db.DoctorRecords.AsNoTracking().SingleAsync(r => r.RecordId == b.RecordId);
        Assert.Equal("Archived", dropped.Status);
        Assert.StartsWith("Same as Dr Shamim Alam", dropped.Note);

        var fixedRows = await svc.FixSpellingAsync(actor, new RecordSpellingRequest { Area = "Purnia", Written = "Purnea" });
        Assert.Equal(2, fixedRows.Data);
        Assert.Empty((await svc.QualityAsync("Purnia")).Spellings);
        Assert.False((await svc.FixSpellingAsync(actor, new RecordSpellingRequest { Area = "Purnia", Written = "Kisanganj" })).Ok);
    }

    [Fact]
    public async Task Areas_take_PIN_starts_and_a_caller_the_team_sets()
    {
        var (db, svc, actor, areas) = await World();
        var id = areas[0].AreaId;
        Assert.False((await svc.SaveAreaAsync(actor, id, new RecordAreaSave { PinPrefixes = new() { "85x3" } })).Ok);
        Assert.False((await svc.SaveAreaAsync(actor, id, new RecordAreaSave { CallerUserId = Guid.NewGuid() })).Ok);
        var r = await svc.SaveAreaAsync(actor, id, new RecordAreaSave { PinPrefixes = new() { "8543", " 8542", "8543" }, Places = new() { "Banmankhi", "Dhamdaha" } });
        Assert.True(r.Ok, r.Message);
        Assert.Equal(new[] { "8543", "8542" }, r.Data!.PinPrefixes.ToArray());
        Assert.Equal(new[] { "Banmankhi", "Dhamdaha" }, r.Data.Places.ToArray());
        var md = RecordCallListText.Markdown(new RecordCallListDto { Area = "Purnia", Caller = "Alisha", Rows = new() { new RecordQualityRowDto
            { Name = "Dr A | B", Phone = "98765 43210", Town = "Purnia", Findings = new() { new RecordFindingDto { Question = "Confirm the PIN code." } } } } }, new DateOnly(2027, 1, 4));
        Assert.Contains("# Call list: Purnia, week of 4 January 2027", md);
        Assert.Contains("| Dr A / B | 98765 43210 | Purnia | Confirm the PIN code. |", md);
    }
}
