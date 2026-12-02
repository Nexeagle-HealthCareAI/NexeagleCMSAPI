using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Asp.Versioning;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Services;
using CMSAPI.Authorization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace CMSAPI.Controllers;

// CMS → Doctors → Doctor Dekho: unclaimed doctors, appointment requests, help calls and follow-ups (claude/unclaimed-doctors-plan.md).
// Everything is passed on to 1HMSAPI after the CMS login and permission checks:
//   unclaimed.view     read everything (patient numbers masked)
//   unclaimed.edit     add and change doctors and clinics, Quick add, import
//   unclaimed.publish  publish, delist, registration check, approve claims, link a doctor to 1HMS
//   requests.handle    work the request, help-call and follow-up queues; patient numbers shown in full
[Authorize]
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/unclaimed")]
[HasPermission("unclaimed.view")]
public class UnclaimedDoctorsController : HealthWikiControllerBase
{
    private const long MaxPhotoBytes = UnclaimedQuickReadService.MaxImageBytes;
    private readonly IUnclaimedDoctorsService _service;
    private readonly IUnclaimedQuickReadService _quickRead;

    public UnclaimedDoctorsController(IUnclaimedDoctorsService service, IUnclaimedQuickReadService quickRead)
    {
        _service = service;
        _quickRead = quickRead;
    }

    private bool ShowMobile => User.Claims.Any(c => c.Type == PermissionConstants.ClaimType && c.Value == "requests.handle");

    private static string Query(params (string Name, string? Value)[] parts) =>
        string.Join("&", parts.Where(p => !string.IsNullOrWhiteSpace(p.Value)).Select(p => $"{p.Name}={Uri.EscapeDataString(p.Value!)}"));

    private Task<IActionResult> Get(string path, string? query = null) => Relay(_service.GetAsync(path, query, Actor, ShowMobile));
    private Task<IActionResult> Post(string path, JsonElement? body = null) => Relay(_service.SendAsync(HttpMethod.Post, path, body, Actor, ShowMobile));
    private async Task<IActionResult> Relay(Task<CMSAPI.Application.Models.HealthWikiProxyResponse> call) => Reply(await call);

    [HttpGet("summary")] public Task<IActionResult> Summary() => Get("summary");

    // The Doctor Dekho section's Overview.
    [HttpGet("overview")]
    public Task<IActionResult> Overview([FromQuery] int days) => Get("overview", Query(("days", days.ToString())));

    // Today: all open work in one list, most urgent first, with the reason. mine=true: mine and nobody's.
    [HttpGet("today")]
    public Task<IActionResult> Today([FromQuery] bool mine) => Get("today", Query(("mine", mine ? "true" : null)));

    // Is this doctor already listed? Checked before saving a new one.
    [HttpGet("doctors/duplicates")]
    public Task<IActionResult> Duplicates([FromQuery] string? name, [FromQuery] string? registrationNumber, [FromQuery] string? city, [FromQuery] Guid? except) =>
        Get("doctors/duplicates", Query(("name", name), ("registrationNumber", registrationNumber), ("city", city), ("except", except?.ToString())));
    [HttpGet("specialties")] public Task<IActionResult> Specialties() => Get("specialties");

    // ---- clinics ---------------------------------------------------------------------------------------------------------

    [HttpGet("clinics")]
    public Task<IActionResult> Clinics([FromQuery] string? city, [FromQuery] string? search) => Get("clinics", Query(("city", city), ("search", search)));

    [HttpGet("clinics/{id:guid}")] public Task<IActionResult> Clinic(Guid id) => Get($"clinics/{id}");

    [HttpPost("clinics"), HasPermission("unclaimed.edit")]
    public Task<IActionResult> SaveClinic([FromBody] JsonElement body) => Post("clinics", body);

    // ---- doctors ---------------------------------------------------------------------------------------------------------

    [HttpGet("doctors")]
    public Task<IActionResult> Doctors([FromQuery] string? status, [FromQuery] string? city, [FromQuery] Guid? specialityId, [FromQuery] bool recheck,
        [FromQuery] bool flagged, [FromQuery] string? search, [FromQuery] int page = 1, [FromQuery] int pageSize = 50) =>
        Get("doctors", Query(("status", status), ("city", city), ("specialityId", specialityId?.ToString()), ("recheck", recheck ? "true" : null),
            ("flagged", flagged ? "true" : null), ("search", search), ("page", page.ToString()), ("pageSize", pageSize.ToString())));

    [HttpGet("doctors/{id:guid}")] public Task<IActionResult> Doctor(Guid id) => Get($"doctors/{id}");

    [HttpPost("doctors"), HasPermission("unclaimed.edit")]
    public Task<IActionResult> CreateDoctor([FromBody] JsonElement body) => Post("doctors", body);

    [HttpPut("doctors/{id:guid}"), HasPermission("unclaimed.edit")]
    public async Task<IActionResult> UpdateDoctor(Guid id, [FromBody] JsonElement body) =>
        Reply(await _service.SendAsync(HttpMethod.Put, $"doctors/{id}", body, Actor, ShowMobile));

    [HttpPost("doctors/{id:guid}/verified"), HasPermission("unclaimed.edit")]
    public Task<IActionResult> Verified(Guid id) => Post($"doctors/{id}/verified");

    [HttpPost("doctors/{id:guid}/publish"), HasPermission("unclaimed.publish")]
    public Task<IActionResult> Publish(Guid id) => Post($"doctors/{id}/publish");

    // { reason: doctor_asked | wrong_data | repeated_failures | not_rechecked | other }
    [HttpPost("doctors/{id:guid}/delist"), HasPermission("unclaimed.publish")]
    public Task<IActionResult> Delist(Guid id, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] JsonElement? body = null) => Post($"doctors/{id}/delist", body);

    [HttpPost("doctors/{id:guid}/registration-checked"), HasPermission("unclaimed.publish")]
    public Task<IActionResult> RegistrationChecked(Guid id) => Post($"doctors/{id}/registration-checked");

    [HttpPost("doctors/{id:guid}/clear-flag"), HasPermission("unclaimed.publish")]
    public Task<IActionResult> ClearFlag(Guid id) => Post($"doctors/{id}/clear-flag");

    // { doctorId } of the doctor's new 1HMS record once the clinic has joined.
    [HttpPost("doctors/{id:guid}/claim"), HasPermission("unclaimed.publish")]
    public Task<IActionResult> Claim(Guid id, [FromBody] JsonElement body) => Post($"doctors/{id}/claim", body);

    // ---- claims and Link to 1HMS -------------------------------------------------------------------------------------------

    // view: check (verified or needing a call), waiting, approved, rejected, hms
    [HttpGet("claims")]
    public Task<IActionResult> Claims([FromQuery] string? view) => Get("claims", Query(("view", view)));

    // { note } — approving takes the "not yet claimed" notice off and sends the clinic the 1HMS offer.
    [HttpPost("claims/{id:guid}/approve"), HasPermission("unclaimed.publish")]
    public Task<IActionResult> ApproveClaim(Guid id, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] JsonElement? body = null) => Post($"claims/{id}/approve", body);

    // { note } is required.
    [HttpPost("claims/{id:guid}/reject"), HasPermission("unclaimed.publish")]
    public Task<IActionResult> RejectClaim(Guid id, [FromBody] JsonElement body) => Post($"claims/{id}/reject", body);

    // { status: interested | demo_booked | joined | not_now }
    [HttpPost("claims/{id:guid}/one-hms"), HasPermission("unclaimed.edit")]
    public Task<IActionResult> OneHms(Guid id, [FromBody] JsonElement body) => Post($"claims/{id}/one-hms", body);

    [HttpGet("doctors/{id:guid}/link-candidates"), HasPermission("unclaimed.publish")]
    public Task<IActionResult> LinkCandidates(Guid id) => Get($"doctors/{id}/link-candidates");

    // ---- Quick add and import --------------------------------------------------------------------------------------------

    // A signboard or visiting-card photo, and/or pasted text, read into a draft. Nothing is saved.
    [HttpPost("quick-read"), HasPermission("unclaimed.edit")]
    [RequestSizeLimit(MaxPhotoBytes + 200_000)]
    public async Task<IActionResult> QuickRead([FromForm] IFormFile? photo, [FromForm] string? text, CancellationToken ct)
    {
        byte[]? bytes = null;
        if (photo is { Length: > 0 })
        {
            if (photo.Length > MaxPhotoBytes) return BadRequest(new { success = false, message = "The photo is too large (up to 4 MB)." });
            using var ms = new MemoryStream();
            await photo.CopyToAsync(ms, ct);
            bytes = ms.ToArray();
        }
        var r = await _quickRead.ReadAsync(text, bytes, photo?.ContentType, ct);
        return r.Ok ? Ok(new { success = true, data = r }) : BadRequest(new { success = false, message = r.Error });
    }

    [HttpGet("import/template"), HasPermission("unclaimed.edit")]
    public async Task<IActionResult> ImportTemplate()
    {
        var file = await _service.DownloadAsync("import/template", Actor);
        return file == null ? StatusCode(502, new { success = false, message = "The template could not be fetched. Please try again." })
            : File(file.Content, file.ContentType, "unclaimed-doctors-template.xlsx");
    }

    // The filled-in template. Without commit=true nothing is saved: the answer is the row-by-row check.
    [HttpPost("import"), HasPermission("unclaimed.edit")]
    [RequestSizeLimit(2_200_000)]
    public async Task<IActionResult> Import(IFormFile? file, [FromQuery] bool commit)
    {
        if (file == null || file.Length == 0) return BadRequest(new { success = false, message = "Choose the filled-in template." });
        if (file.Length > 2_000_000) return BadRequest(new { success = false, message = "The file is too large (up to 2 MB)." });
        await using var stream = file.OpenReadStream();
        return Reply(await _service.UploadAsync("import/file" + (commit ? "?commit=true" : ""), file.FileName, file.ContentType, stream, Actor));
    }

    // ---- requests --------------------------------------------------------------------------------------------------------

    [HttpGet("requests")]
    public Task<IActionResult> Requests([FromQuery] string? status, [FromQuery] bool overdue, [FromQuery] string? assignedTo) =>
        Get("requests", Query(("status", status), ("overdue", overdue ? "true" : null), ("assignedTo", assignedTo)));

    [HttpGet("requests/{id:guid}")] public Task<IActionResult> GetRequest(Guid id) => Get($"requests/{id}");

    // { to } — empty to unassign.
    [HttpPost("requests/{id:guid}/assign"), HasPermission("requests.handle")]
    public Task<IActionResult> AssignRequest(Guid id, [FromBody] JsonElement body) => Post($"requests/{id}/assign", body);

    // { status, date?, time?, tokenNote?, note?, notify? }
    [HttpPost("requests/{id:guid}/outcome"), HasPermission("requests.handle")]
    public Task<IActionResult> RequestOutcome(Guid id, [FromBody] JsonElement body) => Post($"requests/{id}/outcome", body);

    // ---- help calls ------------------------------------------------------------------------------------------------------

    [HttpGet("help-calls")]
    public Task<IActionResult> HelpCalls([FromQuery] string? status, [FromQuery] string? assignedTo) =>
        Get("help-calls", Query(("status", status), ("assignedTo", assignedTo)));

    [HttpGet("help-calls/{id:guid}")] public Task<IActionResult> HelpCall(Guid id) => Get($"help-calls/{id}");

    [HttpPost("help-calls/{id:guid}/assign"), HasPermission("requests.handle")]
    public Task<IActionResult> AssignHelpCall(Guid id, [FromBody] JsonElement body) => Post($"help-calls/{id}/assign", body);

    [HttpPost("help-calls/{id:guid}/outcome"), HasPermission("requests.handle")]
    public Task<IActionResult> HelpCallOutcome(Guid id, [FromBody] JsonElement body) => Post($"help-calls/{id}/outcome", body);

    // ---- follow-ups ------------------------------------------------------------------------------------------------------

    [HttpGet("follow-ups/counts")] public Task<IActionResult> FollowUpCounts() => Get("follow-ups/counts");

    // view: today, waiting, noshow, feedback, due
    [HttpGet("follow-ups")]
    public Task<IActionResult> FollowUps([FromQuery] string? view) => Get("follow-ups", Query(("view", view ?? "today")));

    [HttpGet("follow-ups/sales")] public Task<IActionResult> Sales() => Get("follow-ups/sales");

    [HttpPost("follow-ups/{id:guid}/handled"), HasPermission("requests.handle")]
    public Task<IActionResult> Handled(Guid id, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] JsonElement? body = null) => Post($"follow-ups/{id}/handled", body);

    [HttpPost("job/run"), HasPermission("unclaimed.publish")]
    public Task<IActionResult> RunJob() => Post("job/run");
}
