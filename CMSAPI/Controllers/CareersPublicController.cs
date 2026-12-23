using Asp.Versioning;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using CMSAPI.Application.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CMSAPI.Controllers;

// What nexeagle.com reads and sends for careers, with no sign-in (script 56). Only open jobs are shown, never drafts,
// closed jobs, notify lists or applications.
//   GET  website/public/nexeagle/careers                open jobs
//   GET  website/public/nexeagle/careers/{slug}         one open job, or 404
//   POST website/public/nexeagle/careers/{slug}/apply   the site's form (multipart); slug "general" for no job
// The site's own server forwards the form and the visitor's address (X-Forwarded-For).
[AllowAnonymous]
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/website/public/nexeagle/careers")]
public class CareersPublicController : ControllerBase
{
    private readonly ICareersService _careers;

    public CareersPublicController(ICareersService careers) => _careers = careers;

    [HttpGet]
    public async Task<IActionResult> Jobs(CancellationToken ct)
    {
        Response.Headers["Cache-Control"] = "public, max-age=120";
        return Ok(new { success = true, data = await _careers.OpenJobsAsync(ct) });
    }

    [HttpGet("{slug}")]
    public async Task<IActionResult> Job(string slug, CancellationToken ct)
    {
        var job = await _careers.OpenJobAsync(slug, ct);
        if (job == null) return NotFound(new { success = false, message = "This role is not open." });
        Response.Headers["Cache-Control"] = "public, max-age=120";
        return Ok(new { success = true, data = job });
    }

    [HttpPost("{slug}/apply")]
    [RequestSizeLimit(12_000_000)]
    [RequestFormLimits(MultipartBodyLengthLimit = 12_000_000)]
    public async Task<IActionResult> Apply(string slug, CancellationToken ct)
    {
        if (!Request.HasFormContentType) return BadRequest(new { success = false, message = "Send the form as multipart/form-data." });
        var form = await Request.ReadFormAsync(ct);
        string? V(string k) => form.TryGetValue(k, out var v) ? v.ToString() : null;

        async Task<CareerUpload?> FileOf(string k)
        {
            var f = form.Files.GetFile(k);
            if (f == null || f.Length == 0) return null;
            if (f.Length > CareerRules.MaxFileBytes) return new CareerUpload { FileName = f.FileName, Bytes = new byte[CareerRules.MaxFileBytes + 1] };
            using var ms = new MemoryStream();
            await f.CopyToAsync(ms, ct);
            return new CareerUpload { FileName = f.FileName, Bytes = ms.ToArray() };
        }

        var answers = form.Keys.Where(k => k.StartsWith("answer_", StringComparison.Ordinal))
            .ToDictionary(k => k["answer_".Length..], k => form[k].ToString());
        var application = new CareerApplicationForm
        {
            FullName = V("fullName"), Email = V("email"), Phone = V("phone"), City = V("city"), College = V("college"),
            GraduationYear = V("graduationYear"), Links = V("links"), NoticePeriod = V("noticePeriod"), Letter = V("letter"),
            Answers = answers, Consent = V("consent") is "true" or "on" or "1", SourcePage = V("sourcePage"), Website = V("website"),
            Resume = await FileOf("resume"), LetterFile = await FileOf("letterFile"),
        };

        var ip = Request.Headers["X-Forwarded-For"].ToString().Split(',')[0].Trim();
        if (string.IsNullOrEmpty(ip)) ip = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        var r = await _careers.ApplyAsync(slug, application, ip, ct);
        return r.Ok ? Ok(new { success = true, message = r.Message }) : StatusCode(r.Status, new { success = false, message = r.Message });
    }
}
