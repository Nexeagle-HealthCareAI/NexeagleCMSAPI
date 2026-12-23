using System.Globalization;
using System.Text.Json;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using static CMSAPI.Application.Services.CmsToolKit;

namespace CMSAPI.Application.Services;

/// <summary>
/// The Docs tab of the Daily Work Board for Claude (docs.view, and docs.edit to write). Claude sees the folders and
/// documents the person can see (restricted folders only when the person may open them), reads pages as Markdown and
/// writes pages in Markdown, which are stored as the page editor's own JSON so they open and edit in the CMS like any
/// other page. Every save keeps the text before it as a version, and the Docs log marks it "via Claude". Claude cannot
/// delete, move to the bin, lock a folder or change who may open one, and cannot change uploaded files.
/// </summary>
public class DocsTools : ICmsToolSet
{
    public const string ViewPermission = "docs.view";
    public const string EditPermission = "docs.edit";

    private static readonly HashSet<string> Names = new() { "docs_folders", "docs_list", "doc_read", "docs_folder_create", "doc_save" };

    private readonly IDocsService _docs;

    public DocsTools(IDocsService docs) => _docs = docs;

    public bool Handles(string name) => Names.Contains(name);

    private static DocsActor Actor(ConnectedUser u) => new DocsActor
    {
        UserId = u.UserId,
        CanEdit = Has(u, EditPermission),
        CanDelete = false,
        CanSensitive = Has(u, "docs.sensitive"),
        ViaClaude = true,
    };

    public IEnumerable<BoardTool> List(ConnectedUser u)
    {
        if (!Has(u, ViewPermission)) return System.Array.Empty<BoardTool>();
        var folder = S("The folder: its id from docs_folders, or its name or path (\"Content Playbook\", \"Marketing/Content Playbook\"). Left out: the top level.");
        var tools = new List<BoardTool>
        {
            Tool("docs_folders", "Docs folders", "Every Docs folder you can open, with its id, its path and how many documents it holds.", true),
            Tool("docs_list", "Documents in a folder", "The pages and files in one folder, or every document you can see whose name or text has the search words. " +
                 "Each with its id, kind (Page or File), version, tags and who changed it last.", true,
                ("folder", folder, false),
                ("search", S("Words in the name or text; searches every folder you can see."), false)),
            Tool("doc_read", "Read a document", "One document. A page comes back as Markdown with its version; pass that version to doc_save to change the page. " +
                 "A file (Word, Excel, PDF, picture) comes back as its details only: open it in the CMS.", true,
                ("id", S("The document's id from docs_list."), true)),
        };
        if (Has(u, EditPermission))
        {
            tools.Add(Tool("docs_folder_create", "Make a folder", "Makes a Docs folder, at the top level or inside another folder. If a folder of that name is already there, that one is given back instead of a second.", false,
                ("name", S("The folder's name, up to 150 characters."), true),
                ("parent", S("The folder to put it in: its id or path. Left out: the top level."), false),
                ("color", E("The folder's colour.", DocsRules.FolderColors), false)));
            tools.Add(Tool("doc_save", "Write a page", "Writes a Docs page in Markdown: # headings (up to ###), paragraphs, - bullets, 1. numbered, - [ ] checklists, > quotes, " +
                 "callout boxes (a quote starting > [!NOTE], [!TIP], [!WARNING] or [!IMPORTANT]), ``` code, --- lines, | tables | with a header row, **bold**, *italic*, ~~strike~~, `code` and [links](https://...). " +
                 "Without id it makes a new page in the folder (refused if a page of that name is already there: read it and pass its id). " +
                 "With id and version it replaces that page's text; refused if someone saved it after the version you read. The text before is kept as a version, and the page is marked as changed via Claude. " +
                 "Write what the person asked for; do not invent facts, figures or names.", false,
                ("markdown", S("The whole page in Markdown."), true),
                ("name", S("The page's name. Needed for a new page; for an existing page, a new name renames it."), false),
                ("folder", folder, false),
                ("id", S("The page's id, to replace its text."), false),
                ("version", S("The version doc_read gave, needed with id."), false),
                ("tags", S("Up to 10 tags, separated by commas (replaces the page's tags)."), false)));
        }
        return tools;
    }

    public async Task<BoardToolResult> CallAsync(ConnectedUser u, string name, JsonElement args)
    {
        if (!Has(u, ViewPermission)) return BoardToolResult.Fail("Your role does not open Docs.");
        var write = name is "docs_folder_create" or "doc_save";
        if (write && !Has(u, EditPermission)) return BoardToolResult.Fail("Your role can read Docs but not change them.");
        try
        {
            var actor = Actor(u);
            switch (name)
            {
                case "docs_folders": return await FoldersAsync(actor);
                case "docs_list": return await ListAsync(actor, args);
                case "doc_read": return await ReadAsync(actor, NeedId(args, "id"));
                case "docs_folder_create": return await CreateFolderAsync(actor, args);
                case "doc_save": return await SaveAsync(actor, args);
                default: return BoardToolResult.Fail("There is no tool called " + name + ". Deleting is not possible from Claude.");
            }
        }
        catch (InputException e)
        {
            return BoardToolResult.Fail(e.Message);
        }
    }

    // ── folders ─────────────────────────────────────────────────────────────────────────────────

    /// <summary>"Parent/Child" for each folder, from the flat list the service gives.</summary>
    public static Dictionary<Guid, string> Paths(IReadOnlyList<DocFolderDto> folders)
    {
        var byId = folders.ToDictionary(f => f.FolderId);
        var paths = new Dictionary<Guid, string>();
        foreach (var f in folders)
        {
            var parts = new List<string>();
            var seen = new HashSet<Guid>();
            DocFolderDto? at = f;
            while (at != null && seen.Add(at.FolderId))
            {
                parts.Insert(0, at.Name);
                at = at.ParentId.HasValue && byId.TryGetValue(at.ParentId.Value, out var p) ? p : null;
            }
            paths[f.FolderId] = string.Join("/", parts);
        }
        return paths;
    }

    /// <summary>The folder an argument names: an id, a full path, or a name that only one folder has.</summary>
    public static Guid? FindFolder(IReadOnlyList<DocFolderDto> folders, string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var v = value.Trim().Trim('/');
        if (Guid.TryParse(v, out var id))
            return folders.Any(f => f.FolderId == id) ? id : throw new InputException("No folder you can open has that id. Use docs_folders.");
        var paths = Paths(folders);
        var byPath = paths.Where(p => string.Equals(p.Value, v, StringComparison.OrdinalIgnoreCase)).Select(p => p.Key).ToList();
        if (byPath.Count == 1) return byPath[0];
        var byName = folders.Where(f => string.Equals(f.Name, v, StringComparison.OrdinalIgnoreCase)).ToList();
        if (byName.Count == 1) return byName[0].FolderId;
        if (byName.Count > 1)
            throw new InputException($"More than one folder is called \"{v}\": " + string.Join(", ", byName.Select(f => $"{paths[f.FolderId]} ({f.FolderId})")) + ". Give the path or the id.");
        throw new InputException($"No folder you can open is called \"{v}\". Use docs_folders, or docs_folder_create to make it.");
    }

    private async Task<BoardToolResult> FoldersAsync(DocsActor actor)
    {
        var folders = await _docs.GetFoldersAsync(actor);
        if (folders.Count == 0) return BoardToolResult.Ok("There are no Docs folders you can open yet. Pages can still be kept at the top level, or make a folder with docs_folder_create.");
        var paths = Paths(folders);
        var list = folders.OrderBy(f => paths[f.FolderId], StringComparer.OrdinalIgnoreCase)
            .Select(f => new { id = f.FolderId, path = paths[f.FolderId], documents = f.DocumentCount, restricted = f.IsRestricted ? true : (bool?)null, color = f.Color })
            .ToList();
        return Json($"{list.Count} folder(s) you can open, by path.", list);
    }

    private async Task<BoardToolResult> CreateFolderAsync(DocsActor actor, JsonElement args)
    {
        var name = Need(args, "name");
        var folders = await _docs.GetFoldersAsync(actor);
        var parent = FindFolder(folders, Str(args, "parent"));
        var color = Str(args, "color")?.Trim().ToLowerInvariant();
        if (color != null && !DocsRules.FolderColors.Contains(color)) throw new InputException("color is one of " + string.Join(", ", DocsRules.FolderColors) + ".");

        var same = folders.FirstOrDefault(f => f.ParentId == parent && string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase));
        var paths = Paths(folders);
        if (same != null) return Json("That folder is already there; nothing new was made.", new { id = same.FolderId, path = paths[same.FolderId], documents = same.DocumentCount });

        var r = await _docs.CreateFolderAsync(actor, new SaveDocFolderRequest { Name = name, ParentId = parent, Color = color, IsRestricted = false });
        if (!r.Ok || r.Data == null) return BoardToolResult.Fail(r.Message ?? "The folder could not be made.");
        var path = parent.HasValue ? paths[parent.Value] + "/" + r.Data.Name : r.Data.Name;
        return Json("Folder made, under your name (via Claude).", new { id = r.Data.FolderId, path });
    }

    // ── documents ───────────────────────────────────────────────────────────────────────────────

    private static object Row(DocDto d) => new
    {
        id = d.DocumentId,
        name = d.Name,
        kind = d.Kind,
        folder = d.Path.Count == 0 ? null : string.Join("/", d.Path),
        version = d.VersionNumber,
        tags = d.Tags.Count == 0 ? null : d.Tags,
        changed = IndiaTime(d.UpdatedAt),
        changedBy = d.UpdatedByName,
        type = d.Kind == "Page" ? null : d.ContentType,
    };

    private static string IndiaTime(DateTime utc) =>
        DateTime.SpecifyKind(utc, DateTimeKind.Utc).AddHours(5.5).ToString("d MMM yyyy, HH:mm", CultureInfo.InvariantCulture) + " IST";

    private async Task<BoardToolResult> ListAsync(DocsActor actor, JsonElement args)
    {
        var search = Str(args, "search")?.Trim();
        Guid? folder = null;
        if (!string.IsNullOrEmpty(Str(args, "folder"))) folder = FindFolder(await _docs.GetFoldersAsync(actor), Str(args, "folder"));
        var r = await _docs.ListAsync(actor, string.IsNullOrEmpty(search) ? folder : null, string.IsNullOrEmpty(search) ? null : search);
        if (!r.Ok || r.Data == null) return BoardToolResult.Fail(r.Message ?? "Could not list the documents.");
        var docs = r.Data.AsEnumerable();
        if (!string.IsNullOrEmpty(search) && folder.HasValue) docs = docs.Where(d => d.FolderId == folder);
        var list = docs.OrderByDescending(d => d.UpdatedAt).Take(200).Select(Row).ToList();
        var note = list.Count == 0
            ? (string.IsNullOrEmpty(search) ? "No documents here yet." : $"No document you can see has \"{search}\".")
            : $"{list.Count} document(s), the most recently changed first. Read a page with doc_read.";
        return list.Count == 0 ? BoardToolResult.Ok(note) : Json(note, list);
    }

    /// <summary>What doc_save must be given back: the version number and the moment of the last save.</summary>
    public static string VersionToken(DocDto d) =>
        d.VersionNumber.ToString(CultureInfo.InvariantCulture) + "-" + DateTime.SpecifyKind(d.UpdatedAt, DateTimeKind.Utc).Ticks.ToString(CultureInfo.InvariantCulture);

    private async Task<BoardToolResult> ReadAsync(DocsActor actor, Guid id)
    {
        var r = await _docs.GetAsync(actor, id);
        if (!r.Ok || r.Data == null) return BoardToolResult.Fail(r.Message ?? "Document not found.");
        var d = r.Data;
        if (d.Kind != "Page")
            return Json("A file, not a page: its text is not read here. Open it in the CMS (Daily Work Board → Docs).", new
            {
                id = d.DocumentId, name = d.Name, folder = d.Path.Count == 0 ? null : string.Join("/", d.Path), type = d.ContentType, sizeBytes = d.SizeBytes,
                version = d.VersionNumber, changed = IndiaTime(d.UpdatedAt), changedBy = d.UpdatedByName,
                linkedItems = d.LinkedItems.Count == 0 ? null : d.LinkedItems.Select(i => i.Key + " " + i.Title).ToList(),
            });

        var header = new
        {
            id = d.DocumentId,
            name = d.Name,
            folder = d.Path.Count == 0 ? null : string.Join("/", d.Path),
            version = VersionToken(d),
            tags = d.Tags.Count == 0 ? null : d.Tags,
            changed = IndiaTime(d.UpdatedAt),
            changedBy = d.UpdatedByName,
            linkedItems = d.LinkedItems.Count == 0 ? null : d.LinkedItems.Select(i => i.Key + " " + i.Title).ToList(),
        };
        var markdown = PageMarkdown.ToMarkdown(d.Content);
        var text = Json("The page's details, then its text as Markdown. Colours and highlights on the page are not shown here and are dropped if you save it.", header).Text
            + "\n\n" + (markdown.Length == 0 ? "(The page is empty.)" : markdown);
        if (text.Length > MaxAnswer) text = text.Substring(0, MaxAnswer) + "\n…(cut short: the page is very long; do not save it back from this copy)";
        return BoardToolResult.Ok(text);
    }

    private async Task<BoardToolResult> SaveAsync(DocsActor actor, JsonElement args)
    {
        var markdown = Need(args, "markdown");
        var name = Str(args, "name")?.Trim();
        var tags = ParseTags(Str(args, "tags"));
        var page = PageMarkdown.ToPage(markdown);
        var content = page.ToJsonString();
        if (content.Length > DocsRules.MaxPageContentLength) throw new InputException("This page is too long to save. Split it into smaller pages.");
        var text = PageMarkdown.PlainText(page);

        var idText = Str(args, "id");
        if (string.IsNullOrWhiteSpace(idText))
        {
            if (string.IsNullOrEmpty(name)) throw new InputException("name is needed for a new page.");
            var folders = await _docs.GetFoldersAsync(actor);
            var folder = FindFolder(folders, Str(args, "folder"));
            var here = await _docs.ListAsync(actor, folder, null);
            var same = here.Ok && here.Data != null
                ? here.Data.FirstOrDefault(x => x.Kind == "Page" && x.FolderId == folder && string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase))
                : null;
            if (same != null)
                throw new InputException($"A page called \"{same.Name}\" is already in that folder (id {same.DocumentId}). Read it with doc_read and save with its id and version, or choose another name.");

            var made = await _docs.CreatePageAsync(actor, new CreateDocPageRequest { Name = name, FolderId = folder });
            if (!made.Ok || made.Data == null) return BoardToolResult.Fail(made.Message ?? "The page could not be made.");
            var saved = await _docs.SavePageAsync(actor, made.Data.DocumentId, new SaveDocPageRequest { Content = content, ContentText = text });
            if (!saved.Ok || saved.Data == null) return BoardToolResult.Fail(saved.Message ?? "The page was made but its text could not be saved.");
            if (tags != null) await _docs.UpdateAsync(actor, saved.Data.DocumentId, new UpdateDocRequest { Name = saved.Data.Name, FolderId = saved.Data.FolderId, Tags = tags });
            return Json("Page made under your name (via Claude). It opens in Daily Work Board → Docs.", Saved(saved.Data));
        }

        if (!Guid.TryParse(idText.Trim(), out var id)) throw new InputException($"id \"{idText}\" is not an id from docs_list.");
        var version = Need(args, "version");
        var current = await _docs.GetAsync(actor, id);
        if (!current.Ok || current.Data == null) return BoardToolResult.Fail(current.Message ?? "Document not found.");
        if (current.Data.Kind != "Page") throw new InputException("That document is an uploaded file; only pages can be written from Claude.");
        if (VersionToken(current.Data) != version.Trim())
            throw new InputException($"Someone saved this page after the version you read ({current.Data.UpdatedByName}, {IndiaTime(current.Data.UpdatedAt)}). Read it again with doc_read and work from that.");

        var moveTo = Str(args, "folder") == null ? current.Data.FolderId : FindFolder(await _docs.GetFoldersAsync(actor), Str(args, "folder"));
        var r = await _docs.SavePageAsync(actor, id, new SaveDocPageRequest { Content = content, ContentText = text });
        if (!r.Ok || r.Data == null) return BoardToolResult.Fail(r.Message ?? "The page could not be saved.");
        var result = r.Data;
        var newName = string.IsNullOrEmpty(name) ? result.Name : name;
        if (newName != result.Name || moveTo != result.FolderId || tags != null)
        {
            var u = await _docs.UpdateAsync(actor, id, new UpdateDocRequest { Name = newName, FolderId = moveTo, Tags = tags ?? result.Tags });
            if (!u.Ok || u.Data == null) return BoardToolResult.Fail("The text was saved, but " + (u.Message ?? "the name, folder or tags could not be changed."));
            result = u.Data;
        }
        return Json("Page saved under your name (via Claude); the text before is kept as a version.", Saved(result));
    }

    private static List<string>? ParseTags(string? value)
    {
        if (value == null) return null;
        var tags = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (tags.Count > DocsRules.MaxTags) throw new InputException($"At most {DocsRules.MaxTags} tags.");
        return tags;
    }

    private static object Saved(DocDetailDto d) => new
    {
        id = d.DocumentId,
        name = d.Name,
        folder = d.Path.Count == 0 ? null : string.Join("/", d.Path),
        version = VersionToken(d),
        tags = d.Tags.Count == 0 ? null : d.Tags,
    };
}
