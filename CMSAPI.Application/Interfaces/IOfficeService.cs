using CMSAPI.Application.Models;

namespace CMSAPI.Application.Interfaces;

/// <summary>
/// Opens uploaded Word, Excel and PowerPoint files in the document editor (ONLYOFFICE Docs), and
/// keeps what is edited there as the document's next version.
/// </summary>
public interface IOfficeService
{
    bool IsConfigured { get; }

    /// <summary>
    /// Signed editor settings for one document. mayExport (work.export) decides whether the editor
    /// offers download and print. apiBase: this API's address as the browser reached it.
    /// </summary>
    Task<WorkResult<OfficeOpenDto>> OpenAsync(DocsActor actor, Guid documentId, OfficeOpenRequest request, bool mayExport, string apiBase);

    /// <summary>The file, for the editor's server. No login: the signed link is the proof.</summary>
    Task<WorkResult<DocFileDto>> FileForEditorAsync(Guid documentId, int versionNumber, string? token);

    /// <summary>
    /// The editor reporting on a document (saved, closed, failed). Returns the editor's answer code:
    /// 0 accepted, 1 refused (the editor keeps the file and tries again).
    /// </summary>
    Task<int> CallbackAsync(Guid documentId, string? linkToken, string body, string? authorizationHeader);
}
