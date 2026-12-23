using CMSAPI.Application.Models;

namespace CMSAPI.Application.Interfaces;

/// <summary>Careers on nexeagle.com (script 56): the CMS's Careers and Applications tabs, and the site's job pages and form.</summary>
public interface ICareersService
{
    // CMS → Website → Careers
    Task<CareerJobsDto> JobsAsync(CancellationToken ct = default);
    Task<WorkResult<CareerJobDto>> JobAsync(Guid jobId, CancellationToken ct = default);
    Task<WorkResult<CareerJobDto>> SaveJobAsync(CareersActor actor, Guid? jobId, CareerJobSave save, CancellationToken ct = default);
    Task<WorkResult<CareerJobDto>> SetStatusAsync(CareersActor actor, Guid jobId, string? status, CancellationToken ct = default);

    // CMS → Website → Applications (careers.applications)
    Task<WorkResult<CareerApplicationsDto>> ApplicationsAsync(CareersActor actor, Guid? jobId, bool general, string? stage, string? search, CancellationToken ct = default);
    Task<WorkResult<CareerApplicationDto>> ApplicationAsync(CareersActor actor, Guid applicationId, CancellationToken ct = default);
    Task<WorkResult<CareerApplicationDto>> SetStageAsync(CareersActor actor, Guid applicationId, string? stage, CancellationToken ct = default);
    Task<WorkResult<CareerApplicationDto>> AddNoteAsync(CareersActor actor, Guid applicationId, string? body, CancellationToken ct = default);
    /// <summary>The résumé ("resume") or letter ("letter") file of an application, to stream to the browser.</summary>
    Task<WorkResult<(Stream Content, string Name, string Type)>> FileAsync(CareersActor actor, Guid applicationId, string which, CancellationToken ct = default);

    // nexeagle.com
    Task<List<PublicCareerJobDto>> OpenJobsAsync(CancellationToken ct = default);
    Task<PublicCareerJobDto?> OpenJobAsync(string slug, CancellationToken ct = default);
    /// <summary>One application from the site's form. Slug "general" is an application without a job.</summary>
    Task<WorkResult<Guid?>> ApplyAsync(string slug, CareerApplicationForm form, string? clientIp, CancellationToken ct = default);

    /// <summary>Removes applications, and their files, 12 months after their job closed. Returns how many.</summary>
    Task<int> PurgeAsync(CancellationToken ct = default);
}
