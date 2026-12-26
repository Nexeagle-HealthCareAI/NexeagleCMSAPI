using CMSAPI.Application.Models;

namespace CMSAPI.Application.Interfaces;

/// <summary>
/// Manage Website → Log (script 66): every change that went live on nexeagle.com or Doctor Dekho from the CMS. Page text
/// put live and pull requests merged are written here as they happen (with the text before, for Undo); WorkAsync, every
/// 15 minutes, tells IndexNow about changed pages and, about two weeks later, reads each page's Search Console figures for
/// the week before and the week after. Automatic changes (Claude) are limited per site per day.
/// </summary>
public interface IChangeLog
{
    Task<WorkResult<SiteChangesDto>> ListAsync(string site, int days, CancellationToken ct = default);
    Task<WorkResult<SiteChangeDto>> UndoAsync(WebsiteActor actor, Guid changeId, CancellationToken ct = default);
    Task<int> WorkAsync(CancellationToken ct = default);
    /// <summary>Items for Manage Website → Today: a change that made its page worse.</summary>
    Task<List<FixItemDto>> TasksAsync(string site, CancellationToken ct = default);
}
