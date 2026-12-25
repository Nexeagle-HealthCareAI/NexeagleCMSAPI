using Asp.Versioning;
using CMSAPI.Application.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CMSAPI.Controllers;

// The 1,000-doctor drive page on nexeagle.com (/1000-doctors) reads the marketing WhatsApp number from here, so its
// "Join on WhatsApp" button opens a chat with "JOIN <code>" typed. Only the number goes out: it is printed on the
// page anyway. Nothing about joins or leads is public.
[AllowAnonymous]
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/marketing/drive/public")]
public class DrivePublicController : ControllerBase
{
    private readonly IDriveService _drive;

    public DrivePublicController(IDriveService drive) => _drive = drive;

    [HttpGet]
    [ResponseCache(Duration = 300)]
    public async Task<IActionResult> Get(CancellationToken ct)
    {
        var s = await _drive.SettingsAsync(ct);
        return Ok(new { success = true, data = new { waNumber = s.WaNumber } });
    }
}
