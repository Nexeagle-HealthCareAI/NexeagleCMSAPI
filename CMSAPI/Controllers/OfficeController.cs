using System.Text;
using CMSAPI.Application.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace CMSAPI.Controllers;

// The document editor's own server (ONLYOFFICE Docs) talks to these, not a browser, so there is no
// CMS login here. Each address carries a signed token instead, and saves are signed as well
// (OfficeService explains). The browser's side, the editor's settings, is DocsController.Office.
//   GET  /api/v1/docs/office/file/{id}/{version}?t=   the file, for the editor to open
//   POST /api/v1/docs/office/callback/{id}?t=         the editor's news: saved, closed, failed
[AllowAnonymous]
[ApiController]
[ApiExplorerSettings(IgnoreApi = true)]
[Route("api/v1/docs/office")]
[EnableRateLimiting("OfficeEditor")]
public class OfficeController : ControllerBase
{
    private const int MaxCallbackBytes = 1_000_000;
    private readonly IOfficeService _office;

    public OfficeController(IOfficeService office)
    {
        _office = office;
    }

    [HttpGet("file/{id:guid}/{version:int}")]
    public async Task<IActionResult> File(Guid id, int version, [FromQuery] string? t)
    {
        var result = await _office.FileForEditorAsync(id, version, t);
        if (!result.Ok || result.Data == null) return StatusCode(result.Status, new { success = false, message = result.Message });

        Response.Headers["X-Content-Type-Options"] = "nosniff";
        Response.Headers["Cache-Control"] = "private, no-store";
        return File(result.Data.Content, result.Data.ContentType, result.Data.FileName);
    }

    // The editor expects 200 with {"error":0} when the news is taken, and {"error":1} to try again later.
    [HttpPost("callback/{id:guid}")]
    [RequestSizeLimit(MaxCallbackBytes)]
    public async Task<IActionResult> Callback(Guid id, [FromQuery] string? t)
    {
        string body;
        using (var reader = new StreamReader(Request.Body, Encoding.UTF8))
            body = await reader.ReadToEndAsync();
        // The editor's container is set to sign in its own header (JWT_HEADER=AuthorizationJwt), so its token
        // never meets the CMS login check on Authorization. Authorization is still read, in case it is not.
        var signedHeader = Request.Headers["AuthorizationJwt"].ToString();
        if (string.IsNullOrEmpty(signedHeader)) signedHeader = Request.Headers.Authorization.ToString();
        var code = await _office.CallbackAsync(id, t, body, signedHeader);
        return Ok(new { error = code });
    }
}
