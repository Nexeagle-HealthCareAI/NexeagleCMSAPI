using System.Text.Json;
using CMSAPI.Application.Models;

namespace CMSAPI.Application.Interfaces;

/// <summary>nexeagle.com's site content (script 57): drafts in the CMS, published copies on the site.</summary>
public interface ISiteContentService
{
    Task<WorkResult<SiteContentDto>> GetAsync(string? site, CancellationToken ct = default);
    Task<WorkResult<SiteContentSectionDto>> SaveDraftAsync(WebsiteActor actor, string? site, string key, JsonElement value, CancellationToken ct = default);
    Task<WorkResult<SiteContentSectionDto>> DiscardAsync(WebsiteActor actor, string? site, string key, CancellationToken ct = default);
    Task<WorkResult<SiteContentDto>> PublishAsync(WebsiteActor actor, string? site, IReadOnlyList<string>? keys, CancellationToken ct = default);
    /// <summary>The published sections only, for the site. A section never published is left out (the site keeps its own text).</summary>
    Task<Dictionary<string, JsonElement>> PublishedAsync(string? site, CancellationToken ct = default);
}
