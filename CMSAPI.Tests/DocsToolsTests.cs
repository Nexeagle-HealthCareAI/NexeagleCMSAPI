#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using CMSAPI.Application.Services;
using Xunit;

// Docs through Claude: pages go in and out as Markdown but are kept as the page editor's JSON, a role without
// docs.edit can only read, a save is refused when someone saved after the version Claude read, and nothing deletes.
public class DocsToolsTests
{
    private static ConnectedUser Person(params string[] permissions) => new ConnectedUser
    {
        ConnectionId = Guid.NewGuid(), UserId = Guid.NewGuid(), FullName = "Tasquil Noori",
        Permissions = new HashSet<string>(permissions.Append("work.claude")),
    };

    private static JsonElement Args(object o) => JsonDocument.Parse(JsonSerializer.Serialize(o)).RootElement.Clone();

    // ── Markdown ↔ page ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Markdown_becomes_the_page_editors_blocks()
    {
        var page = PageMarkdown.ToPage(string.Join("\n",
            "# Content Playbook",
            "",
            "Tasquil is the face of **NexEagle**, with [the playbook](https://claude.ai/x).",
            "",
            "- one",
            "    - nested",
            "- two",
            "",
            "1. first",
            "2. second",
            "",
            "- [ ] to do",
            "- [x] done",
            "",
            "> [!WARNING]",
            "> No patient data.",
            "",
            "| Platform | Job |",
            "| --- | --- |",
            "| LinkedIn | Credibility |",
            "",
            "---"));

        var types = page["content"]!.AsArray().Select(n => (string?)n!["type"]).ToList();
        Assert.Equal(new[] { "heading", "paragraph", "bulletList", "orderedList", "taskList", "callout", "table", "horizontalRule" }, types);

        var para = page["content"]![1]!["content"]!.AsArray();
        Assert.Contains(para, n => (string?)n!["text"] == "NexEagle" && (string?)n["marks"]![0]!["type"] == "bold");
        Assert.Contains(para, n => (string?)n!["text"] == "the playbook" && (string?)n["marks"]![0]!["attrs"]!["href"] == "https://claude.ai/x");

        var nested = page["content"]![2]!["content"]![0]!["content"]![1]!;
        Assert.Equal("bulletList", (string?)nested["type"]);
        Assert.True(page["content"]![4]!["content"]![1]!["attrs"]!["checked"]!.GetValue<bool>());
        Assert.Equal("warning", (string?)page["content"]![5]!["attrs"]!["tone"]);
        Assert.Equal("tableHeader", (string?)page["content"]![6]!["content"]![0]!["content"]![0]!["type"]);
        Assert.Equal("tableCell", (string?)page["content"]![6]!["content"]![1]!["content"]![0]!["type"]);
    }

    [Fact]
    public void A_page_read_back_as_Markdown_makes_the_same_page_again()
    {
        var md = string.Join("\n",
            "## Pillars",
            "",
            "Proof carries *half* the weight, with ~~old~~ `code` and a [link](https://nexeagle.com).",
            "",
            "- Proof",
            "    - Live hospitals",
            "- Vita",
            "",
            "3. three",
            "4. four",
            "",
            "- [x] Docs tools",
            "",
            "> A quote",
            "",
            "> [!TIP]",
            "> Record once, cut many.",
            "",
            "| A | B |",
            "| --- | --- |",
            "| 1 | 2 \\| 3 |",
            "",
            "```bash",
            "dotnet test",
            "```");
        var once = PageMarkdown.ToPage(md);
        var back = PageMarkdown.ToMarkdown(once.ToJsonString());
        var twice = PageMarkdown.ToPage(back);
        Assert.Equal(once.ToJsonString(), twice.ToJsonString());
        Assert.Contains("| 1 | 2 \\| 3 |", back);
        Assert.Contains("> [!TIP]", back);
    }

    [Fact]
    public void Text_that_looks_like_Markdown_stays_text()
    {
        var page = PageMarkdown.ToPage("Price 2 * 3 and snake_case_name, and \\*not bold\\*.");
        var text = page["content"]![0]!["content"]!.AsArray();
        Assert.Single(text);
        Assert.Equal("Price 2 * 3 and snake_case_name, and *not bold*.", (string?)text[0]!["text"]);

        var stars = new JsonObject
        {
            ["type"] = "doc",
            ["content"] = new JsonArray(new JsonObject { ["type"] = "paragraph", ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "1. not a list *really*" }) }),
        };
        var again = PageMarkdown.ToPage(PageMarkdown.ToMarkdown(stars.ToJsonString()));
        Assert.Equal("paragraph", (string?)again["content"]![0]!["type"]);
        Assert.Equal("1. not a list *really*", (string?)again["content"]![0]!["content"]![0]!["text"]);
    }

    [Fact]
    public void Unsafe_links_stay_text_and_an_empty_page_is_one_empty_paragraph()
    {
        var page = PageMarkdown.ToPage("[click](javascript:alert(1))");
        Assert.Null(page["content"]![0]!["content"]![0]!["marks"]);
        var empty = PageMarkdown.ToPage("   ");
        Assert.Equal("{\"type\":\"doc\",\"content\":[{\"type\":\"paragraph\"}]}", empty.ToJsonString());
        Assert.Equal(string.Empty, PageMarkdown.ToMarkdown(null));
        Assert.Equal("old plain page", PageMarkdown.ToMarkdown("old plain page"));
    }

    [Fact]
    public void Plain_text_for_search_has_one_line_per_block()
    {
        var page = PageMarkdown.ToPage("# Title\n\nFirst **bold**\n\n- item");
        Assert.Equal("Title\nFirst bold\nitem", PageMarkdown.PlainText(page));
    }

    // ── tools ───────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Docs_tools_follow_the_role_and_none_delete()
    {
        var tools = new DocsTools(new FakeDocs());
        Assert.Empty(tools.List(Person("work.view")));
        var read = tools.List(Person("docs.view")).Select(t => t.Name).ToList();
        Assert.Equal(new[] { "docs_folders", "docs_list", "doc_read" }, read);
        var write = tools.List(Person("docs.view", "docs.edit")).Select(t => t.Name).ToList();
        Assert.Contains("doc_save", write);
        Assert.Contains("docs_folder_create", write);
        Assert.DoesNotContain(write, n => n.Contains("delete") || n.Contains("bin") || n.Contains("access"));
        Assert.Contains("Docs (folders, reading and writing pages)", ClaudeConnectRules.Areas(new HashSet<string> { "docs.view", "docs.edit" }));
    }

    [Fact]
    public async Task A_reader_cannot_write()
    {
        var fake = new FakeDocs();
        var r = await new DocsTools(fake).CallAsync(Person("docs.view"), "doc_save", Args(new { name = "x", markdown = "y" }));
        Assert.True(r.IsError);
        Assert.Empty(fake.Pages);
    }

    [Fact]
    public async Task A_folder_is_made_once_and_a_page_goes_in_it_as_editor_json_marked_via_Claude()
    {
        var fake = new FakeDocs();
        var tools = new DocsTools(fake);
        var u = Person("docs.view", "docs.edit");

        var f1 = await tools.CallAsync(u, "docs_folder_create", Args(new { name = "Content Playbook", color = "blue" }));
        var f2 = await tools.CallAsync(u, "docs_folder_create", Args(new { name = "content playbook" }));
        Assert.False(f1.IsError, f1.Text);
        Assert.Contains("already there", f2.Text);
        Assert.Single(fake.Folders);

        var r = await tools.CallAsync(u, "doc_save", Args(new { name = "1 Story", folder = "Content Playbook", markdown = "# Story\n\nProof first.", tags = "playbook, story" }));
        Assert.False(r.IsError, r.Text);
        var page = fake.Pages.Single();
        Assert.Equal(fake.Folders[0].FolderId, page.FolderId);
        Assert.StartsWith("{\"type\":\"doc\"", page.Content);
        Assert.Equal("Story\nProof first.", fake.Texts[page.DocumentId]);
        Assert.Equal(new[] { "playbook", "story" }, page.Tags);
        Assert.True(fake.LastActor!.ViaClaude);
        Assert.False(fake.LastActor.CanDelete);

        var dup = await tools.CallAsync(u, "doc_save", Args(new { name = "1 story", folder = "Content Playbook", markdown = "again" }));
        Assert.True(dup.IsError);
        Assert.Single(fake.Pages);
    }

    [Fact]
    public async Task A_page_is_replaced_only_from_the_version_read()
    {
        var fake = new FakeDocs();
        var tools = new DocsTools(fake);
        var u = Person("docs.view", "docs.edit");
        await tools.CallAsync(u, "doc_save", Args(new { name = "Plan", markdown = "first" }));
        var id = fake.Pages.Single().DocumentId;

        var read = await tools.CallAsync(u, "doc_read", Args(new { id }));
        Assert.Contains("first", read.Text);
        var version = DocsTools.VersionToken(fake.Pages.Single());

        fake.Touch(id); // someone saves in the CMS meanwhile
        var stale = await tools.CallAsync(u, "doc_save", Args(new { id, version, markdown = "second" }));
        Assert.True(stale.IsError);
        Assert.Contains("Someone saved", stale.Text);

        var fresh = DocsTools.VersionToken(fake.Pages.Single());
        var ok = await tools.CallAsync(u, "doc_save", Args(new { id, version = fresh, markdown = "second", name = "Plan v2" }));
        Assert.False(ok.IsError, ok.Text);
        Assert.Equal("second", fake.Texts[id]);
        Assert.Equal("Plan v2", fake.Pages.Single().Name);
    }

    // ── a Docs service in memory ────────────────────────────────────────────────────────────────

    public sealed class FakeDocs : IDocsService
    {
        public List<DocFolderDto> Folders { get; } = new();
        public List<DocDetailDto> Pages { get; } = new();
        public Dictionary<Guid, string?> Texts { get; } = new();
        public DocsActor? LastActor { get; private set; }

        private List<string> PathOf(Guid? folderId)
        {
            var path = new List<string>();
            var f = Folders.FirstOrDefault(x => x.FolderId == folderId);
            while (f != null) { path.Insert(0, f.Name); f = Folders.FirstOrDefault(x => x.FolderId == f.ParentId); }
            return path;
        }

        public void Touch(Guid id) => Pages.Single(p => p.DocumentId == id).UpdatedAt = DateTime.UtcNow.AddMinutes(1);

        public Task<List<DocFolderDto>> GetFoldersAsync(DocsActor actor) { LastActor = actor; return Task.FromResult(Folders.ToList()); }

        public Task<WorkResult<DocFolderDto>> CreateFolderAsync(DocsActor actor, SaveDocFolderRequest request)
        {
            LastActor = actor;
            var f = new DocFolderDto { FolderId = Guid.NewGuid(), ParentId = request.ParentId, Name = request.Name, Color = request.Color, UpdatedAt = DateTime.UtcNow };
            Folders.Add(f);
            return Task.FromResult(WorkResult<DocFolderDto>.Success(f));
        }

        public Task<WorkResult<List<DocDto>>> ListAsync(DocsActor actor, Guid? folderId, string? search)
        {
            LastActor = actor;
            var list = Pages.Where(p => search != null ? (Texts.GetValueOrDefault(p.DocumentId) ?? "").Contains(search) || p.Name.Contains(search) : p.FolderId == folderId).Cast<DocDto>().ToList();
            return Task.FromResult(WorkResult<List<DocDto>>.Success(list));
        }

        public Task<WorkResult<DocDetailDto>> GetAsync(DocsActor actor, Guid documentId)
        {
            LastActor = actor;
            var p = Pages.FirstOrDefault(x => x.DocumentId == documentId);
            return Task.FromResult(p == null ? WorkResult<DocDetailDto>.Fail(404, "Document not found.") : WorkResult<DocDetailDto>.Success(p));
        }

        public Task<WorkResult<DocDetailDto>> CreatePageAsync(DocsActor actor, CreateDocPageRequest request)
        {
            LastActor = actor;
            var p = new DocDetailDto
            {
                DocumentId = Guid.NewGuid(), FolderId = request.FolderId, Kind = "Page", Name = request.Name, VersionNumber = 1,
                CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow, Path = PathOf(request.FolderId),
            };
            Pages.Add(p);
            return Task.FromResult(WorkResult<DocDetailDto>.Success(p));
        }

        public Task<WorkResult<DocDetailDto>> SavePageAsync(DocsActor actor, Guid documentId, SaveDocPageRequest request)
        {
            LastActor = actor;
            var p = Pages.Single(x => x.DocumentId == documentId);
            if (actor.ViaClaude && !string.IsNullOrEmpty(p.Content)) p.VersionNumber++;
            p.Content = request.Content;
            Texts[documentId] = request.ContentText;
            p.UpdatedAt = DateTime.UtcNow;
            return Task.FromResult(WorkResult<DocDetailDto>.Success(p));
        }

        public Task<WorkResult<DocDetailDto>> UpdateAsync(DocsActor actor, Guid documentId, UpdateDocRequest request)
        {
            LastActor = actor;
            var p = Pages.Single(x => x.DocumentId == documentId);
            p.Name = request.Name;
            p.FolderId = request.FolderId;
            p.Path = PathOf(request.FolderId);
            p.Tags = request.Tags ?? p.Tags;
            return Task.FromResult(WorkResult<DocDetailDto>.Success(p));
        }

        public Task<WorkResult<DocFolderDto>> UpdateFolderAsync(DocsActor actor, Guid folderId, SaveDocFolderRequest request) => throw new NotSupportedException();
        public Task<WorkResult<List<Guid>>> GetFolderAccessAsync(DocsActor actor, Guid folderId) => throw new NotSupportedException();
        public Task<WorkResult<List<Guid>>> SetFolderAccessAsync(DocsActor actor, Guid folderId, SetDocFolderAccessRequest request) => throw new NotSupportedException();
        public Task<WorkResult<bool>> DeleteFolderAsync(DocsActor actor, Guid folderId) => throw new NotSupportedException();
        public Task<WorkResult<bool>> RestoreFolderAsync(DocsActor actor, Guid folderId) => throw new NotSupportedException();
        public Task<bool> CanSeeDocumentAsync(DocsActor actor, Guid documentId) => Task.FromResult(Pages.Any(p => p.DocumentId == documentId));
        public Task<WorkResult<DocDetailDto>> UploadAsync(DocsActor actor, Guid? folderId, string fileName, string? contentType, long sizeBytes, Stream content) => throw new NotSupportedException();
        public Task<WorkResult<DocDetailDto>> SaveEditedFileAsync(DocsActor actor, Guid documentId, Stream content, long sizeBytes, int? baseVersion, string? detail) => throw new NotSupportedException();
        public Task<WorkResult<DocFileDto>> OpenFileAsync(DocsActor actor, Guid documentId, Guid? versionId) => throw new NotSupportedException();
        public Task<WorkResult<bool>> DeleteAsync(DocsActor actor, Guid documentId) => throw new NotSupportedException("Claude never deletes.");
        public Task<WorkResult<DocDetailDto>> RestoreAsync(DocsActor actor, Guid documentId) => throw new NotSupportedException();
        public Task<WorkResult<DocBinDto>> GetBinAsync(DocsActor actor) => throw new NotSupportedException();
        public Task<WorkResult<List<DocLogDto>>> GetLogAsync(DocsActor actor, Guid documentId) => throw new NotSupportedException();
        public Task<WorkResult<List<DocDto>>> GetItemDocumentsAsync(DocsActor actor, Guid workItemId) => throw new NotSupportedException();
        public Task<WorkResult<bool>> LinkAsync(DocsActor actor, Guid workItemId, Guid documentId) => throw new NotSupportedException();
        public Task<WorkResult<bool>> UnlinkAsync(DocsActor actor, Guid workItemId, Guid documentId) => throw new NotSupportedException();
    }
}
