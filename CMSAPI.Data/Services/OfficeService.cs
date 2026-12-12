using System.Text.Json;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using CMSAPI.Application.Services;
using CMSAPI.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CMSAPI.Data.Services;

/// <summary>
/// Uploaded Word, Excel and PowerPoint files in the document editor (ONLYOFFICE Docs, its own container).
///
/// How a document travels
///   1. The browser asks OpenAsync for settings. They name the file by a signed link, say whether the
///      person may edit, download and print, and are signed with the secret this API shares with the
///      editor, so the browser cannot change them.
///   2. The editor's server fetches the file through that link (FileForEditorAsync). No login is
///      involved; the link works for one version for FileLinkLife.
///   3. When the last person editing closes the file, the editor posts "ready to save" with an address
///      of the edited file (CallbackAsync). This API checks the post's signature, fetches the file from
///      the editor's own server and nowhere else, and keeps it as the next version, in the name of a
///      person who was editing and still may.
/// Who may see a document is the same as everywhere in Docs: it is asked of DocsService.
/// </summary>
public class OfficeService : IOfficeService
{
    private readonly CmsDbContext _db;
    private readonly IDocsService _docs;
    private readonly IDocFileStore _files;
    private readonly ICmsAuthRepository _auth;
    private readonly HttpClient _http;
    private readonly OfficeSettings _settings;
    private readonly ILogger<OfficeService> _log;

    public OfficeService(CmsDbContext db, IDocsService docs, IDocFileStore files, ICmsAuthRepository auth,
        HttpClient http, OfficeSettings settings, ILogger<OfficeService> log)
    {
        _db = db;
        _docs = docs;
        _files = files;
        _auth = auth;
        _http = http;
        _settings = settings;
        _log = log;
    }

    public bool IsConfigured => _settings.IsConfigured;

    private string Secret => _settings.JwtSecret ?? string.Empty;

    // ── 1. Settings for the browser ─────────────────────────────────────────────────────────────

    public async Task<WorkResult<OfficeOpenDto>> OpenAsync(DocsActor actor, Guid documentId, OfficeOpenRequest request, bool mayExport, string apiBase)
    {
        if (!IsConfigured) return WorkResult<OfficeOpenDto>.Fail(503, "The document editor is not set up on this server yet.");
        if (!await _docs.CanSeeDocumentAsync(actor, documentId)) return WorkResult<OfficeOpenDto>.Fail(404, "Document not found.");

        var doc = await _db.WorkDocuments.AsNoTracking().FirstOrDefaultAsync(d => d.DocumentId == documentId && !d.IsDeleted);
        if (doc == null) return WorkResult<OfficeOpenDto>.Fail(404, "Document not found.");
        if (doc.Kind != "File") return WorkResult<OfficeOpenDto>.Fail(400, "Pages open in the CMS page editor.");
        var documentType = OfficeRules.DocumentType(doc.Name);
        if (documentType == null) return WorkResult<OfficeOpenDto>.Fail(400, "This type of file opens in the normal preview.");
        if (!_files.IsConfigured) return WorkResult<OfficeOpenDto>.Fail(503, "File storage is not set up yet, so files cannot be opened.");

        if (request.Edit && !actor.CanEdit) return WorkResult<OfficeOpenDto>.Fail(403, "You cannot change documents.");
        if (request.Edit && !OfficeRules.CanEdit(doc.Name))
            return WorkResult<OfficeOpenDto>.Fail(400, "Older .doc, .xls and .ppt files can be viewed here but not edited. Save it as .docx, .xlsx or .pptx and upload that.");

        var name = actor.UserId.HasValue
            ? await _db.CmsUsers.AsNoTracking().Where(u => u.UserId == actor.UserId.Value).Select(u => u.FullName).FirstOrDefaultAsync()
            : null;

        var api = (string.IsNullOrWhiteSpace(_settings.CallbackBaseUrl) ? apiBase : _settings.CallbackBaseUrl!).TrimEnd('/');
        var version = doc.VersionNumber;
        var link = OfficeRules.FileLinkToken(documentId, version, DateTime.UtcNow.Add(OfficeRules.FileLinkLife), Secret);
        var edit = request.Edit;

        var editorConfig = new Dictionary<string, object?>
        {
            ["mode"] = edit ? "edit" : "view",
            ["lang"] = "en",
            ["region"] = "en-IN",
            ["user"] = new Dictionary<string, object?>
            {
                ["id"] = actor.UserId?.ToString() ?? "guest",
                ["name"] = string.IsNullOrWhiteSpace(name) ? "CMS user" : name,
            },
            ["customization"] = new Dictionary<string, object?>
            {
                // Edits are kept in the editor while people work and saved here as one new version when
                // the last of them closes the file, so a version is a finished piece of work, not a keystroke.
                ["autosave"] = true,
                ["forcesave"] = false,
                ["compactHeader"] = true,
                ["toolbarNoTabs"] = false,
                ["uiTheme"] = "theme-light",
                ["help"] = false,
                ["feedback"] = false,
                ["plugins"] = false,
                ["macros"] = false,
            },
        };
        if (edit)
            editorConfig["callbackUrl"] = $"{api}/api/v1/docs/office/callback/{documentId}?t={Uri.EscapeDataString(OfficeRules.CallbackToken(documentId, Secret))}";

        var config = new Dictionary<string, object?>
        {
            ["type"] = request.Embedded && !edit ? "embedded" : "desktop",
            ["documentType"] = documentType,
            ["document"] = new Dictionary<string, object?>
            {
                ["fileType"] = OfficeRules.Ending(doc.Name).TrimStart('.'),
                ["key"] = OfficeRules.DocumentKey(documentId, version),
                ["title"] = doc.Name,
                ["url"] = $"{api}/api/v1/docs/office/file/{documentId}/{version}?t={Uri.EscapeDataString(link)}",
                ["permissions"] = new Dictionary<string, object?>
                {
                    ["edit"] = edit,
                    ["review"] = edit,
                    ["comment"] = edit,
                    ["fillForms"] = edit,
                    // Downloads and printing leave the screen, so they follow work.export as in the rest
                    // of Docs. Copying inside the file is needed to edit it, so editors keep it.
                    ["download"] = mayExport,
                    ["print"] = mayExport,
                    ["copy"] = mayExport || edit,
                    ["modifyFilter"] = edit,
                    ["modifyContentControl"] = edit,
                },
            },
            ["editorConfig"] = editorConfig,
        };
        config["token"] = OfficeRules.SignJwt(config, Secret);

        return WorkResult<OfficeOpenDto>.Success(new OfficeOpenDto
        {
            DocumentServerUrl = _settings.DocumentServerUrl!.TrimEnd('/'),
            Config = config,
            CanEdit = actor.CanEdit && OfficeRules.CanEdit(doc.Name),
            VersionNumber = version,
        });
    }

    // ── 2. The file, for the editor's server ────────────────────────────────────────────────────

    public async Task<WorkResult<DocFileDto>> FileForEditorAsync(Guid documentId, int versionNumber, string? token)
    {
        if (!IsConfigured) return WorkResult<DocFileDto>.Fail(503, "The document editor is not set up.");
        if (!OfficeRules.FileLinkOk(token, documentId, versionNumber, Secret, DateTime.UtcNow))
            return WorkResult<DocFileDto>.Fail(403, "This link is not valid or has run out.");

        var doc = await _db.WorkDocuments.AsNoTracking().FirstOrDefaultAsync(d => d.DocumentId == documentId && !d.IsDeleted && d.Kind == "File");
        if (doc == null) return WorkResult<DocFileDto>.Fail(404, "Document not found.");

        var key = doc.StorageKey;
        var name = doc.Name;
        if (doc.VersionNumber != versionNumber)
        {
            var older = await _db.DocVersions.AsNoTracking().FirstOrDefaultAsync(v => v.DocumentId == documentId && v.VersionNumber == versionNumber);
            if (older == null) return WorkResult<DocFileDto>.Fail(404, "That version was not found.");
            key = older.StorageKey;
            name = older.Name;
        }
        if (string.IsNullOrEmpty(key)) return WorkResult<DocFileDto>.Fail(404, "The file is missing from storage.");

        try
        {
            return WorkResult<DocFileDto>.Success(new DocFileDto
            {
                Content = await _files.OpenAsync(key),
                FileName = name,
                ContentType = OfficeRules.ContentTypeOf(name),
            });
        }
        catch (FileNotFoundException)
        {
            return WorkResult<DocFileDto>.Fail(404, "The file is missing from storage.");
        }
        catch (DocStorageException ex)
        {
            return WorkResult<DocFileDto>.Fail(503, "The file could not be opened: " + ex.Message);
        }
    }

    // ── 3. The editor reporting back ────────────────────────────────────────────────────────────

    public async Task<int> CallbackAsync(Guid documentId, string? linkToken, string body, string? authorizationHeader)
    {
        if (!IsConfigured || !OfficeRules.CallbackOk(linkToken, documentId, Secret)) return 1;

        // The editor signs what it sends: as "token" in the body, or in the Authorization header with
        // the body under "payload". Only the signed copy is believed.
        string? token = null;
        try
        {
            using var raw = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
            if (raw.RootElement.ValueKind == JsonValueKind.Object && raw.RootElement.TryGetProperty("token", out var t) && t.ValueKind == JsonValueKind.String)
                token = t.GetString();
        }
        catch (JsonException)
        {
            return 1;
        }
        if (token == null && authorizationHeader != null && authorizationHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            token = authorizationHeader.Substring(7).Trim();

        var signed = OfficeRules.ReadJwt(token, Secret, DateTime.UtcNow);
        if (signed == null)
        {
            _log.LogWarning("Document editor callback for {DocumentId} had no valid signature", documentId);
            return 1;
        }
        var data = signed.Value.TryGetProperty("payload", out var inner) && inner.ValueKind == JsonValueKind.Object ? inner : signed.Value;

        var status = data.TryGetProperty("status", out var s) && s.ValueKind == JsonValueKind.Number ? s.GetInt32() : 0;
        var key = data.TryGetProperty("key", out var k) && k.ValueKind == JsonValueKind.String ? k.GetString() : null;
        var fromVersion = OfficeRules.VersionOfKey(key, documentId);
        if (fromVersion == null)
        {
            _log.LogWarning("Document editor callback for {DocumentId} named another document ({Key})", documentId, key);
            return 1;
        }

        // 1 being edited, 4 closed with no changes: nothing to keep. 3 and 7: the editor could not save.
        if (status == 3 || status == 7) _log.LogWarning("Document editor could not save {DocumentId} (status {Status})", documentId, status);
        if (status != 2 && status != 6) return 0;

        var url = data.TryGetProperty("url", out var u) && u.ValueKind == JsonValueKind.String ? u.GetString() : null;
        if (!OfficeRules.FromEditorServer(url, new[] { _settings.DocumentServerUrl, _settings.InternalUrl }))
        {
            _log.LogWarning("Document editor callback for {DocumentId} pointed outside the editor's server", documentId);
            return 1;
        }

        // The editor may post the same save twice when an answer is slow: keep it once.
        var marker = $"[{key}]";
        if (await _db.DocAccessLogs.AsNoTracking().AnyAsync(l => l.DocumentId == documentId && l.Action == "edit" && l.Detail != null && l.Detail.EndsWith(marker)))
            return 0;

        var actor = await EditorActorAsync(documentId, data);
        if (actor == null)
        {
            _log.LogWarning("Document editor save for {DocumentId}: none of the people editing may still change it", documentId);
            return 1;
        }

        byte[] bytes;
        try
        {
            using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
            if (!response.IsSuccessStatusCode) return 1;
            if (response.Content.Headers.ContentLength > DocsRules.MaxFileBytes) return 1;
            await using var stream = await response.Content.ReadAsStreamAsync();
            using var copy = new MemoryStream();
            var buffer = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(buffer, 0, buffer.Length)) > 0)
            {
                if (copy.Length + read > DocsRules.MaxFileBytes) return 1;
                copy.Write(buffer, 0, read);
            }
            bytes = copy.ToArray();
        }
        catch (Exception ex) when (ex is HttpRequestException || ex is TaskCanceledException || ex is IOException)
        {
            _log.LogWarning(ex, "Could not fetch the edited file for {DocumentId}", documentId);
            return 1;
        }

        var current = await _db.WorkDocuments.AsNoTracking().Where(d => d.DocumentId == documentId).Select(d => d.VersionNumber).FirstOrDefaultAsync();
        var detail = current == fromVersion
            ? $"Edited in the document editor {marker}"
            : $"Edited in the document editor, from version {fromVersion} {marker}";

        using var content = new MemoryStream(bytes);
        var saved = await _docs.SaveEditedFileAsync(actor, documentId, content, bytes.Length, detail);
        if (!saved.Ok)
        {
            _log.LogWarning("Edited file for {DocumentId} was not kept: {Reason}", documentId, saved.Message);
            return saved.Status == 404 || saved.Status == 403 || saved.Status == 413 || saved.Status == 400 ? 0 : 1;
        }
        return 0;
    }

    /// <summary>
    /// Whose name the new version goes in: the first person the editor lists who is still active, may
    /// edit documents, and may still see this one. Permissions are read now, not when they opened it.
    /// </summary>
    private async Task<DocsActor?> EditorActorAsync(Guid documentId, JsonElement data)
    {
        var ids = new List<Guid>();
        if (data.TryGetProperty("users", out var users) && users.ValueKind == JsonValueKind.Array)
            foreach (var u in users.EnumerateArray())
                if (u.ValueKind == JsonValueKind.String && Guid.TryParse(u.GetString(), out var id) && !ids.Contains(id)) ids.Add(id);
        if (data.TryGetProperty("actions", out var actions) && actions.ValueKind == JsonValueKind.Array)
            foreach (var a in actions.EnumerateArray())
                if (a.ValueKind == JsonValueKind.Object && a.TryGetProperty("userid", out var uid) && uid.ValueKind == JsonValueKind.String
                    && Guid.TryParse(uid.GetString(), out var id) && !ids.Contains(id)) ids.Add(id);

        foreach (var id in ids)
        {
            var active = await _db.CmsUsers.AsNoTracking().AnyAsync(u => u.UserId == id && u.IsActive);
            if (!active) continue;
            var perms = await _auth.GetEffectivePermissionsAsync(id);
            if (!perms.Contains("docs.view") || !perms.Contains("docs.edit")) continue;
            var actor = new DocsActor { UserId = id, CanEdit = true, CanDelete = perms.Contains("docs.delete"), CanSensitive = perms.Contains("docs.sensitive") };
            if (await _docs.CanSeeDocumentAsync(actor, documentId)) return actor;
        }
        return null;
    }
}
