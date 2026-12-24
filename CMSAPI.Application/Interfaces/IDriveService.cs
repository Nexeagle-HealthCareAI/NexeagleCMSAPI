using CMSAPI.Application.Models;

namespace CMSAPI.Application.Interfaces;

/// <summary>Marketing → 1,000-doctor drive (script 60). keywords.view reads, keywords.edit makes links and changes settings.</summary>
public interface IDriveService
{
    Task<DriveOverviewDto> OverviewAsync(CancellationToken ct = default);
    Task<List<DriveLinkDto>> LinksAsync(CancellationToken ct = default);
    Task<WorkResult<DriveLinkDto>> CreateLinkAsync(DriveActor actor, DriveLinkSave save, CancellationToken ct = default);
    Task<DriveSettingsDto> SettingsAsync(CancellationToken ct = default);
    Task<WorkResult<DriveSettingsDto>> SaveSettingsAsync(DriveActor actor, DriveSettingsSave save, CancellationToken ct = default);
}
