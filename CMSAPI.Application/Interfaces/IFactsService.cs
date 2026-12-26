using CMSAPI.Application.Models;

namespace CMSAPI.Application.Interfaces;

/// <summary>
/// Manage Website → Facts (script 67): the facts each site wants given the same way everywhere (name, phone, email,
/// office, prices), and where they are read from: the sites' key pages, llms.txt and Markdown copy, and the directory
/// listings. CheckAsync reads each source with an address and records which facts it shows, misses or contradicts;
/// it runs by itself every week. website.view to see, website.edit to change facts and listings.
/// </summary>
public interface IFactsService
{
    Task<SiteFactsDto> GetAsync(string site, CancellationToken ct = default);
    Task<WorkResult<SiteFactDto>> SaveFactAsync(WebsiteActor actor, SiteFactSave save, CancellationToken ct = default);
    Task<WorkResult<FactSourceDto>> SaveSourceAsync(WebsiteActor actor, FactSourceSave save, CancellationToken ct = default);
    /// <summary>Reads every source of the site with an address (or only those not read in a week) and records the findings.</summary>
    Task<WorkResult<SiteFactsDto>> CheckAsync(string site, bool onlyDue, CancellationToken ct = default);
    /// <summary>Items for Manage Website → Today: a page or listing that contradicts a fact.</summary>
    Task<List<FixItemDto>> TasksAsync(string site, CancellationToken ct = default);
}
