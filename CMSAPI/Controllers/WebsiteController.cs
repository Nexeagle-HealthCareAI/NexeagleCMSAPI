using System.Security.Claims;
using Asp.Versioning;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using CMSAPI.Authorization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CMSAPI.Controllers;

// CMS → Marketing → Manage Website: places served, page text, coverage, fix list, today and page check; doctors (script 48);
// the SEO monitor: ranks per town, site health, AI search, weekly reports and Hindi condition names (script 50).
// Every route needs website.view; drafts need website.edit; applying text and changing places need website.publish
// (checked in the service). Plan: claude/cms-marketing-tab-plan.md. Tables: 42_CMSDatabase_Manage_Website.sql.
[Authorize]
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/website")]
[HasPermission("website.view")]
public class WebsiteController : ControllerBase
{
    private readonly IWebsiteService _website;

    public WebsiteController(IWebsiteService website) => _website = website;

    private bool Has(string permission) => User.HasClaim(PermissionConstants.ClaimType, permission);

    private WebsiteActor Actor => new()
    {
        UserId = Guid.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id) ? id : Guid.Empty,
        Name = User.FindFirst("name")?.Value ?? User.FindFirst(ClaimTypes.Email)?.Value ?? "Someone",
        CanEdit = Has("website.edit"),
        CanPublish = Has("website.publish"),
    };

    private IActionResult Reply<T>(WorkResult<T> result) => result.Ok
        ? Ok(new { success = true, data = result.Data, message = result.Message })
        : StatusCode(result.Status, new { success = false, message = result.Message });

    private IActionResult Data<T>(T data) => Ok(new { success = true, data });

    [HttpGet("today")]
    public async Task<IActionResult> Today([FromQuery] string? site, CancellationToken ct) => Data(await _website.TodayAsync(site, ct));

    [HttpGet("coverage")]
    public async Task<IActionResult> Coverage([FromQuery] string? site, CancellationToken ct) => Data(await _website.CoverageAsync(site, ct));

    [HttpGet("fixes")]
    public async Task<IActionResult> Fixes([FromQuery] string? site, CancellationToken ct) => Data(await _website.FixListAsync(site, ct));

    [HttpGet("places")]
    public async Task<IActionResult> Places([FromQuery] string? site, CancellationToken ct) => Data(await _website.PlacesAsync(site, ct));

    [HttpPost("places")]
    public async Task<IActionResult> CreatePlace([FromBody] SitePlaceSave save, CancellationToken ct) => Reply(await _website.CreatePlaceAsync(Actor, save, ct));

    [HttpPut("places/{id:guid}")]
    public async Task<IActionResult> UpdatePlace(Guid id, [FromBody] SitePlaceSave save, CancellationToken ct) => Reply(await _website.UpdatePlaceAsync(Actor, id, save, ct));

    [HttpGet("pages")]
    public async Task<IActionResult> Pages([FromQuery] string? site, CancellationToken ct) => Data(await _website.PageTextsAsync(site, ct));

    [HttpGet("page")]
    public async Task<IActionResult> Page([FromQuery] string? site, [FromQuery] string? path, CancellationToken ct) => Reply(await _website.PageTextAsync(site, path, ct));

    [HttpPut("page")]
    public async Task<IActionResult> SaveDraft([FromBody] PageTextSave save, CancellationToken ct) => Reply(await _website.SaveDraftAsync(Actor, save, ct));

    [HttpPost("page/apply")]
    public async Task<IActionResult> Apply([FromBody] PageTextRef page, CancellationToken ct) => Reply(await _website.ApplyDraftAsync(Actor, page, ct));

    [HttpPost("page/discard")]
    public async Task<IActionResult> Discard([FromBody] PageTextRef page, CancellationToken ct) => Reply(await _website.DiscardDraftAsync(Actor, page, ct));

    [HttpGet("work-pages")]
    public async Task<IActionResult> WorkPages([FromQuery] string? site, CancellationToken ct) => Data(await _website.WorkPagesAsync(site, ct));

    [HttpGet("suggest")]
    public async Task<IActionResult> Suggest([FromQuery] string? site, [FromQuery] string? path, CancellationToken ct) => Reply(await _website.SuggestAsync(site, path, ct));

    /// <summary>Reads the sitemap and works out coverage again now, instead of waiting for the next background run.</summary>
    [HttpPost("refresh")]
    public async Task<IActionResult> Refresh([FromQuery] string? site, CancellationToken ct)
    {
        if (!Actor.CanEdit) return StatusCode(403, new { success = false, message = "Needs the website.edit permission." });
        await _website.WarmAsync(site ?? "doctordekho", ct);
        return Ok(new { success = true, message = "Refreshed." });
    }

    [HttpPost("check")]
    public async Task<IActionResult> Check([FromBody] PageCheckRequest request, CancellationToken ct) => Reply(await _website.CheckPageAsync(request, ct));

    // ── Doctors: each Doctor Dekho doctor's page and the links to it (script 48) ──────────

    [HttpGet("doctors")]
    public async Task<IActionResult> Doctors([FromServices] IDoctorPresenceService doctors, [FromQuery] string? view, [FromQuery] string? search, CancellationToken ct) =>
        Data(await doctors.ListAsync(view, search, ct));

    [HttpPut("doctors/{key}/listing")]
    public async Task<IActionResult> DoctorListing([FromServices] IDoctorPresenceService doctors, string key, [FromBody] DoctorListingRequest request) =>
        Reply(await doctors.SetListingAsync(Actor, key, request));

    [HttpPost("doctors/{key}/asked")]
    public async Task<IActionResult> DoctorAsked([FromServices] IDoctorPresenceService doctors, string key) => Reply(await doctors.AskedAsync(Actor, key));

    [HttpPut("doctors/{key}/listings/{directory}")]
    public async Task<IActionResult> DoctorDirectory([FromServices] IDoctorPresenceService doctors, string key, string directory, [FromBody] DoctorListingSave save) =>
        Reply(await doctors.SaveListingAsync(Actor, key, directory, save, false));

    [HttpGet("google-doctors")]
    public async Task<IActionResult> GoogleDoctors([FromServices] IGoogleDoctorLeadService leads, [FromQuery] string? town, [FromQuery] string? status, [FromQuery] int page = 1, CancellationToken ct = default) =>
        Data(await leads.ListAsync(town, status, page, ct));

    [HttpPost("google-doctors/search")]
    [HasPermission("website.edit")]
    public async Task<IActionResult> GoogleDoctorsSearch([FromServices] IGoogleDoctorLeadService leads, [FromBody] GoogleDoctorSearchRequest req, CancellationToken ct) =>
        Reply(await leads.SearchAsync(Actor, req.Town, ct));

    [HttpPut("google-doctors/{placeId}")]
    [HasPermission("website.edit")]
    public async Task<IActionResult> GoogleDoctorSave([FromServices] IGoogleDoctorLeadService leads, string placeId, [FromBody] GoogleDoctorLeadSave save, CancellationToken ct) =>
        Reply(await leads.SaveAsync(Actor, placeId, save, false, ct));

    [HttpGet("doctor-records")]
    public async Task<IActionResult> DoctorRecords([FromServices] IDoctorRecordsService records, CancellationToken ct) =>
        Data(await records.ListAsync(ct));

    [HttpPost("doctor-records")]
    [HasPermission("website.edit")]
    public async Task<IActionResult> DoctorRecordAdd([FromServices] IDoctorRecordsService records, [FromBody] DoctorRecordSave save, CancellationToken ct) =>
        Reply(await records.SaveAsync(Actor, null, save, false, ct));

    [HttpPut("doctor-records/{id:guid}")]
    [HasPermission("website.edit")]
    public async Task<IActionResult> DoctorRecordUpdate([FromServices] IDoctorRecordsService records, Guid id, [FromBody] DoctorRecordSave save, CancellationToken ct) =>
        Reply(await records.SaveAsync(Actor, id, save, false, ct));

    [HttpPost("doctor-records/import")]
    [HasPermission("website.edit")]
    public async Task<IActionResult> DoctorRecordImport([FromServices] IDoctorRecordsService records, [FromBody] DoctorRecordImport body, CancellationToken ct) =>
        Reply(await records.ImportAsync(Actor, body.Rows, false, ct));

    // ── Doctor records → Quality and call lists (MARKETING-11) ─────────────────

    [HttpGet("doctor-records/quality")]
    public async Task<IActionResult> RecordsQuality([FromServices] IDoctorRecordsQuality q, [FromQuery] string? area, CancellationToken ct) =>
        Data(await q.QualityAsync(string.IsNullOrWhiteSpace(area) ? null : area, ct));

    [HttpGet("doctor-records/call-list")]
    public async Task<IActionResult> RecordsCallList([FromServices] IDoctorRecordsQuality q, [FromQuery] string area, CancellationToken ct) =>
        Reply(await q.CallListAsync(area, ct));

    [HttpPost("doctor-records/calls")]
    [HasPermission("website.edit")]
    public async Task<IActionResult> RecordsCall([FromServices] IDoctorRecordsQuality q, [FromQuery] string row, [FromBody] RecordCallRequest req, CancellationToken ct) =>
        Reply(await q.LogCallAsync(Actor, row, req, ct));

    [HttpPost("doctor-records/pairs")]
    [HasPermission("website.edit")]
    public async Task<IActionResult> RecordsPair([FromServices] IDoctorRecordsQuality q, [FromBody] RecordPairRequest req, CancellationToken ct) =>
        Reply(await q.PairAsync(Actor, req, ct));

    [HttpPost("doctor-records/spelling")]
    [HasPermission("website.edit")]
    public async Task<IActionResult> RecordsSpelling([FromServices] IDoctorRecordsQuality q, [FromBody] RecordSpellingRequest req, CancellationToken ct) =>
        Reply(await q.FixSpellingAsync(Actor, req, ct));

    [HttpPut("doctor-records/areas/{id:guid}")]
    [HasPermission("website.edit")]
    public async Task<IActionResult> RecordsArea([FromServices] IDoctorRecordsQuality q, Guid id, [FromBody] RecordAreaSave save, CancellationToken ct) =>
        Reply(await q.SaveAreaAsync(Actor, id, save, ct));

    /// <summary>This week's call lists into Docs → Doctor records, under the person's name.</summary>
    [HttpPost("doctor-records/call-lists/docs")]
    [HasPermission("website.edit")]
    public async Task<IActionResult> RecordsCallListsToDocs([FromServices] IDoctorRecordsQuality q, CancellationToken ct) =>
        Reply(await q.SaveCallListsAsync(new DocsActor
        {
            UserId = Actor.UserId, CanEdit = User.Claims.Any(c => c.Type == PermissionConstants.ClaimType && c.Value == "docs.edit"),
        }, ct));

    /// <summary>What Google shows for a place on the call list, for the call only: never saved or exported.</summary>
    [HttpGet("doctor-records/google/{placeId}")]
    public async Task<IActionResult> DoctorRecordGoogle([FromServices] IGoogleDoctorLeadService leads, string placeId, CancellationToken ct) =>
        Data(await leads.PlaceAsync(placeId, ct));

    [HttpPost("doctors/refresh")]
    [HasPermission("website.edit")]
    public async Task<IActionResult> DoctorsRefresh([FromServices] IDoctorPresenceService doctors, CancellationToken ct)
    {
        var n = await doctors.RefreshAsync(ct);
        return Ok(new { success = true, data = n, message = n == 0 ? "Doctor Dekho could not be read; try again later." : $"{n} doctors read." });
    }

    // ── SEO monitor (script 50) ─────────────────────────────────────────────

    [HttpGet("seo/ranks")]
    public async Task<IActionResult> Ranks([FromServices] ISeoMonitorService seo, [FromQuery] string? site, CancellationToken ct) => Data(await seo.RanksAsync(site, ct));

    [HttpGet("seo/progress")]
    public async Task<IActionResult> Progress([FromServices] ISeoProgressService progress, [FromQuery] string? site, [FromQuery] string? town, CancellationToken ct) =>
        Data(await progress.ProgressAsync(site, town, ct));

    [HttpGet("seo/health")]
    public async Task<IActionResult> Health([FromServices] ISeoMonitorService seo, [FromQuery] string? site, CancellationToken ct) => Data(await seo.HealthAsync(site, ct));

    [HttpPost("seo/health/read")]
    [HasPermission("website.edit")]
    public async Task<IActionResult> ReadPages([FromServices] ISeoMonitorService seo, [FromQuery] string? site, CancellationToken ct)
    {
        var n = await seo.ReadPagesAsync(site ?? "doctordekho", 60, ct);
        return Ok(new { success = true, data = n, message = n == 0 ? "The sitemap could not be read; try again later." : $"{n} pages read. The rest are read in the background each night." });
    }

    [HttpPost("seo/indexnow")]
    public async Task<IActionResult> IndexNow([FromServices] ISeoMonitorService seo, [FromQuery] string? site, CancellationToken ct) =>
        Reply(await seo.SendIndexNowAsync(Actor, site ?? "doctordekho", ct));

    [HttpGet("seo/ai")]
    public async Task<IActionResult> Ai([FromServices] ISeoMonitorService seo, [FromQuery] string? site, CancellationToken ct) => Data(await seo.AiAsync(site, ct));

    [HttpPost("seo/ai/checks")]
    public async Task<IActionResult> AiCheck([FromServices] ISeoMonitorService seo, [FromBody] AiCheckSave save, CancellationToken ct) =>
        Reply(await seo.SaveAiCheckAsync(Actor, save, false, ct));

    [HttpGet("seo/reports")]
    public async Task<IActionResult> Reports([FromServices] ISeoMonitorService seo, [FromQuery] string? site, CancellationToken ct) => Data(await seo.ReportsAsync(site, ct));

    [HttpPost("seo/reports")]
    public async Task<IActionResult> MakeReport([FromServices] ISeoMonitorService seo, [FromQuery] string? site, CancellationToken ct) => Reply(await seo.MakeReportAsync(Actor, site, ct));

    [HttpGet("seo/conditions")]
    public async Task<IActionResult> Conditions([FromServices] ISeoMonitorService seo, CancellationToken ct) => Data(await seo.ConditionNamesAsync(ct));

    [HttpPut("seo/conditions/{slug}")]
    public async Task<IActionResult> SaveCondition([FromServices] ISeoMonitorService seo, string slug, [FromBody] ConditionNameSave save, CancellationToken ct) =>
        Reply(await seo.SaveConditionNameAsync(Actor, slug, save, ct));
}
