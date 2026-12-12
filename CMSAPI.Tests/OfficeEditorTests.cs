#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using CMSAPI.Application.Services;
using CMSAPI.Data;
using CMSAPI.Data.Services;
using CMSAPI.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

// Docs in the document editor (ONLYOFFICE): signed settings, signed links, who may edit, download and
// print, and saves coming back as the next version, once, in the name of someone who may still edit.
public class OfficeEditorTests
{
    private const string Secret = "test-office-secret-0123456789-abcdefghij";
    private const string EditorServer = "http://151.185.45.77:8085";
    private static readonly Guid Asha = Guid.NewGuid();
    private static readonly Guid Bilal = Guid.NewGuid();

    // ── The rules on their own ──────────────────────────────────────────────────────────────────

    [Fact]
    public void Jwt_ReadsBackWhatWasSigned_AndRefusesAnyChange()
    {
        var token = OfficeRules.SignJwt(new Dictionary<string, object?> { ["mode"] = "view", ["n"] = 4 }, Secret);
        var read = OfficeRules.ReadJwt(token, Secret, DateTime.UtcNow);
        Assert.NotNull(read);
        Assert.Equal("view", read!.Value.GetProperty("mode").GetString());

        var parts = token.Split('.');
        var forged = OfficeRules.Base64Url(Encoding.UTF8.GetBytes("{\"mode\":\"edit\",\"n\":4}"));
        Assert.Null(OfficeRules.ReadJwt($"{parts[0]}.{forged}.{parts[2]}", Secret, DateTime.UtcNow));
        Assert.Null(OfficeRules.ReadJwt(token, Secret + "x", DateTime.UtcNow));
        Assert.Null(OfficeRules.ReadJwt("not.a.token", Secret, DateTime.UtcNow));

        var none = OfficeRules.Base64Url(Encoding.UTF8.GetBytes("{\"alg\":\"none\"}"));
        Assert.Null(OfficeRules.ReadJwt($"{none}.{parts[1]}.", Secret, DateTime.UtcNow));

        var old = OfficeRules.SignJwt(new Dictionary<string, object?> { ["exp"] = DateTimeOffset.UtcNow.AddMinutes(-1).ToUnixTimeSeconds() }, Secret);
        Assert.Null(OfficeRules.ReadJwt(old, Secret, DateTime.UtcNow));
    }

    [Fact]
    public void FileLink_WorksForOneVersionUntilItRunsOut()
    {
        var doc = Guid.NewGuid();
        var token = OfficeRules.FileLinkToken(doc, 3, DateTime.UtcNow.AddHours(1), Secret);
        Assert.True(OfficeRules.FileLinkOk(token, doc, 3, Secret, DateTime.UtcNow));
        Assert.False(OfficeRules.FileLinkOk(token, doc, 2, Secret, DateTime.UtcNow));
        Assert.False(OfficeRules.FileLinkOk(token, Guid.NewGuid(), 3, Secret, DateTime.UtcNow));
        Assert.False(OfficeRules.FileLinkOk(token, doc, 3, Secret, DateTime.UtcNow.AddHours(2)));
        Assert.False(OfficeRules.FileLinkOk("9999999999.abc", doc, 3, Secret, DateTime.UtcNow));

        Assert.True(OfficeRules.CallbackOk(OfficeRules.CallbackToken(doc, Secret), doc, Secret));
        Assert.False(OfficeRules.CallbackOk(OfficeRules.CallbackToken(doc, Secret), Guid.NewGuid(), Secret));
    }

    [Fact]
    public void FileTypes_KeysAndTheEditorsServer()
    {
        Assert.Equal("slide", OfficeRules.DocumentType("Pitch.PPTX"));
        Assert.Equal("word", OfficeRules.DocumentType("old.doc"));
        Assert.Equal("cell", OfficeRules.DocumentType("budget.xlsx"));
        Assert.Null(OfficeRules.DocumentType("scan.pdf"));
        Assert.True(OfficeRules.CanEdit("deck.pptx"));
        Assert.False(OfficeRules.CanEdit("deck.ppt"));

        var doc = Guid.NewGuid();
        Assert.Equal(7, OfficeRules.VersionOfKey(OfficeRules.DocumentKey(doc, 7), doc));
        Assert.Null(OfficeRules.VersionOfKey(OfficeRules.DocumentKey(Guid.NewGuid(), 7), doc));

        var servers = new[] { EditorServer, null };
        Assert.True(OfficeRules.FromEditorServer("http://151.185.45.77:8085/cache/files/data/x/output.pptx", servers));
        Assert.False(OfficeRules.FromEditorServer("http://151.185.45.77:5002/api/v1/docs", servers));
        Assert.False(OfficeRules.FromEditorServer("http://169.254.169.254/latest/meta-data", servers));
        Assert.False(OfficeRules.FromEditorServer("file:///etc/passwd", servers));
    }

    // ── The service ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Open_SignsSettings_AndEditDownloadPrintFollowPermissions()
    {
        var s = await NewSpaceAsync();
        var deck = await UploadAsync(s, "Pitch.pptx");

        var view = await s.Office.OpenAsync(Reader(Bilal), deck, new OfficeOpenRequest { Embedded = true }, mayExport: false, "http://api.test");
        Assert.True(view.Ok);
        Assert.Equal(EditorServer, view.Data!.DocumentServerUrl);
        var signed = OfficeRules.ReadJwt((string)view.Data.Config["token"]!, Secret, DateTime.UtcNow)!.Value;
        Assert.Equal("view", signed.GetProperty("editorConfig").GetProperty("mode").GetString());
        Assert.Equal("embedded", signed.GetProperty("type").GetString());
        Assert.Equal("slide", signed.GetProperty("documentType").GetString());
        Assert.False(signed.GetProperty("editorConfig").TryGetProperty("callbackUrl", out _));
        var perms = signed.GetProperty("document").GetProperty("permissions");
        Assert.False(perms.GetProperty("edit").GetBoolean());
        Assert.False(perms.GetProperty("download").GetBoolean());
        Assert.False(perms.GetProperty("print").GetBoolean());
        Assert.StartsWith($"http://callback.test/api/v1/docs/office/file/{deck}/1?t=", signed.GetProperty("document").GetProperty("url").GetString());

        // Someone without docs.edit cannot ask to edit.
        Assert.Equal(403, (await s.Office.OpenAsync(Reader(Bilal), deck, new OfficeOpenRequest { Edit = true }, true, "http://api.test")).Status);

        var edit = await s.Office.OpenAsync(Editor(Asha), deck, new OfficeOpenRequest { Edit = true, Embedded = true }, mayExport: true, "http://api.test");
        var e = OfficeRules.ReadJwt((string)edit.Data!.Config["token"]!, Secret, DateTime.UtcNow)!.Value;
        Assert.Equal("edit", e.GetProperty("editorConfig").GetProperty("mode").GetString());
        Assert.Equal("desktop", e.GetProperty("type").GetString());
        Assert.Equal("Asha Rao", e.GetProperty("editorConfig").GetProperty("user").GetProperty("name").GetString());
        Assert.StartsWith($"http://callback.test/api/v1/docs/office/callback/{deck}?t=", e.GetProperty("editorConfig").GetProperty("callbackUrl").GetString());
        Assert.True(e.GetProperty("document").GetProperty("permissions").GetProperty("download").GetBoolean());
    }

    [Fact]
    public async Task Open_RefusesWhatTheEditorShouldNotOpen()
    {
        var s = await NewSpaceAsync();
        var old = await UploadAsync(s, "minutes.doc");
        var pdf = await UploadAsync(s, "scan.pdf");

        Assert.True((await s.Office.OpenAsync(Reader(Bilal), old, new OfficeOpenRequest(), false, "http://api.test")).Ok);
        Assert.Equal(400, (await s.Office.OpenAsync(Editor(Asha), old, new OfficeOpenRequest { Edit = true }, false, "http://api.test")).Status);
        Assert.Equal(400, (await s.Office.OpenAsync(Editor(Asha), pdf, new OfficeOpenRequest(), false, "http://api.test")).Status);
        Assert.Equal(404, (await s.Office.OpenAsync(Editor(Asha), Guid.NewGuid(), new OfficeOpenRequest(), false, "http://api.test")).Status);

        var off = await NewSpaceAsync(configured: false);
        var deck = await UploadAsync(off, "Pitch.pptx");
        Assert.Equal(503, (await off.Office.OpenAsync(Editor(Asha), deck, new OfficeOpenRequest(), false, "http://api.test")).Status);
    }

    [Fact]
    public async Task FileForEditor_NeedsTheSignedLink()
    {
        var s = await NewSpaceAsync();
        var deck = await UploadAsync(s, "Pitch.pptx", "slides v1");
        var token = OfficeRules.FileLinkToken(deck, 1, DateTime.UtcNow.AddHours(1), Secret);

        var ok = await s.Office.FileForEditorAsync(deck, 1, token);
        Assert.True(ok.Ok);
        Assert.Equal("slides v1", new StreamReader(ok.Data!.Content).ReadToEnd());
        Assert.Equal(403, (await s.Office.FileForEditorAsync(deck, 1, "nope")).Status);
        Assert.Equal(403, (await s.Office.FileForEditorAsync(deck, 2, token)).Status);
    }

    [Fact]
    public async Task Callback_KeepsTheEditedFileAsTheNextVersion_Once()
    {
        var s = await NewSpaceAsync();
        var deck = await UploadAsync(s, "Pitch.pptx", "slides v1");
        s.Web.Reply = "slides v2";

        var body = Signed(new { key = OfficeRules.DocumentKey(deck, 1), status = 2, url = EditorServer + "/cache/files/out.pptx", users = new[] { Asha.ToString() } });
        Assert.Equal(0, await s.Office.CallbackAsync(deck, OfficeRules.CallbackToken(deck, Secret), body, null));

        var doc = await s.Db.WorkDocuments.SingleAsync(d => d.DocumentId == deck);
        Assert.Equal(2, doc.VersionNumber);
        Assert.Equal(Asha, doc.UpdatedByUserId);
        Assert.Equal("slides v2", Encoding.UTF8.GetString(s.Store.Saved[doc.StorageKey!]));
        Assert.Single(await s.Db.DocVersions.Where(v => v.DocumentId == deck).ToListAsync());
        Assert.Equal(EditorServer + "/cache/files/out.pptx", s.Web.Asked.Single());

        // The editor sends the same save again: it is not kept twice.
        Assert.Equal(0, await s.Office.CallbackAsync(deck, OfficeRules.CallbackToken(deck, Secret), body, null));
        Assert.Equal(2, (await s.Db.WorkDocuments.SingleAsync(d => d.DocumentId == deck)).VersionNumber);
    }

    [Fact]
    public async Task Callback_RefusesUnsignedForeignOrUnauthorisedSaves()
    {
        var s = await NewSpaceAsync();
        var deck = await UploadAsync(s, "Pitch.pptx");
        var link = OfficeRules.CallbackToken(deck, Secret);
        var key = OfficeRules.DocumentKey(deck, 1);

        // Not signed by the editor.
        var plain = JsonSerializer.Serialize(new { key, status = 2, url = EditorServer + "/x", users = new[] { Asha.ToString() } });
        Assert.Equal(1, await s.Office.CallbackAsync(deck, link, plain, null));
        // The address is wrong.
        Assert.Equal(1, await s.Office.CallbackAsync(deck, "bad", Signed(new { key, status = 2, url = EditorServer + "/x", users = new[] { Asha.ToString() } }), null));
        // The file is somewhere other than the editor's server.
        Assert.Equal(1, await s.Office.CallbackAsync(deck, link, Signed(new { key, status = 2, url = "http://evil.test/x", users = new[] { Asha.ToString() } }), null));
        // Bilal may only read.
        Assert.Equal(1, await s.Office.CallbackAsync(deck, link, Signed(new { key, status = 2, url = EditorServer + "/x", users = new[] { Bilal.ToString() } }), null));
        // Closed without changes: nothing to keep, and that is fine.
        Assert.Equal(0, await s.Office.CallbackAsync(deck, link, Signed(new { key, status = 4 }), null));

        Assert.Empty(s.Web.Asked);
        Assert.Equal(1, (await s.Db.WorkDocuments.SingleAsync(d => d.DocumentId == deck)).VersionNumber);
    }

    [Fact]
    public async Task Callback_ReadsTheTokenFromTheHeaderToo()
    {
        var s = await NewSpaceAsync();
        var deck = await UploadAsync(s, "Pitch.pptx");
        var header = "Bearer " + OfficeRules.SignJwt(new { payload = new { key = OfficeRules.DocumentKey(deck, 1), status = 2, url = EditorServer + "/o", users = new[] { Asha.ToString() } } }, Secret);
        Assert.Equal(0, await s.Office.CallbackAsync(deck, OfficeRules.CallbackToken(deck, Secret), "{\"status\":2}", header));
        Assert.Equal(2, (await s.Db.WorkDocuments.SingleAsync(d => d.DocumentId == deck)).VersionNumber);
    }

    // ── Setting up ──────────────────────────────────────────────────────────────────────────────

    private static string Signed(object payload) =>
        JsonSerializer.Serialize(new { token = OfficeRules.SignJwt(payload, Secret) });

    private static DocsActor Editor(Guid id) => new DocsActor { UserId = id, CanEdit = true };
    private static DocsActor Reader(Guid id) => new DocsActor { UserId = id };

    private static async Task<Guid> UploadAsync(Space s, string name, string text = "file")
    {
        var r = await s.Docs.UploadAsync(Editor(Asha), null, name, "application/octet-stream", Encoding.UTF8.GetByteCount(text), new MemoryStream(Encoding.UTF8.GetBytes(text)));
        Assert.True(r.Ok, r.Message);
        return r.Data!.DocumentId;
    }

    private sealed class Space
    {
        public CmsDbContext Db = null!;
        public DocsService Docs = null!;
        public OfficeService Office = null!;
        public MemoryStore Store = null!;
        public FakeWeb Web = null!;
    }

    private static async Task<Space> NewSpaceAsync(bool configured = true)
    {
        var db = new CmsDbContext(new DbContextOptionsBuilder<CmsDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        db.CmsUsers.Add(new CmsUser { UserId = Asha, FullName = "Asha Rao", Email = "asha@example.com", IsActive = true, CreatedAt = DateTime.UtcNow });
        db.CmsUsers.Add(new CmsUser { UserId = Bilal, FullName = "Bilal Khan", Email = "bilal@example.com", IsActive = true, CreatedAt = DateTime.UtcNow });
        await db.SaveChangesAsync();

        var store = new MemoryStore();
        var docs = new DocsService(db, store);
        var web = new FakeWeb();
        var auth = new FakeAuth(new Dictionary<Guid, List<string>>
        {
            [Asha] = new List<string> { "docs.view", "docs.edit" },
            [Bilal] = new List<string> { "docs.view" },
        });
        var settings = configured
            ? new OfficeSettings { DocumentServerUrl = EditorServer, JwtSecret = Secret, CallbackBaseUrl = "http://callback.test" }
            : new OfficeSettings();
        var office = new OfficeService(db, docs, store, auth, new HttpClient(web), settings, NullLogger<OfficeService>.Instance);
        return new Space { Db = db, Docs = docs, Office = office, Store = store, Web = web };
    }

    public sealed class MemoryStore : IDocFileStore
    {
        public readonly Dictionary<string, byte[]> Saved = new Dictionary<string, byte[]>();
        public bool IsConfigured => true;

        public async Task SaveAsync(string key, Stream content, string contentType)
        {
            using var copy = new MemoryStream();
            await content.CopyToAsync(copy);
            Saved[key] = copy.ToArray();
        }

        public Task<Stream> OpenAsync(string key) =>
            Saved.TryGetValue(key, out var b) ? Task.FromResult<Stream>(new MemoryStream(b)) : throw new FileNotFoundException(key);
    }

    /// <summary>Stands in for the editor's server handing over the edited file.</summary>
    public sealed class FakeWeb : HttpMessageHandler
    {
        public string Reply = "edited";
        public readonly List<string> Asked = new List<string>();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Asked.Add(request.RequestUri!.ToString());
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Encoding.UTF8.GetBytes(Reply)) });
        }
    }

    public sealed class FakeAuth : ICmsAuthRepository
    {
        private readonly Dictionary<Guid, List<string>> _perms;
        public FakeAuth(Dictionary<Guid, List<string>> perms) { _perms = perms; }

        public Task<List<string>> GetEffectivePermissionsAsync(Guid userId) =>
            Task.FromResult(_perms.TryGetValue(userId, out var p) ? p : new List<string>());

        public Task<CmsUser?> GetUserByEmailAsync(string email) => throw new NotSupportedException();
        public Task<CmsUser?> GetUserByIdAsync(Guid userId) => throw new NotSupportedException();
        public Task<CmsUser?> GetUserByEmailOrPhoneAsync(string identifier) => throw new NotSupportedException();
        public Task<List<string>> GetUserRoleNamesAsync(Guid userId) => throw new NotSupportedException();
        public Task AddRefreshTokenAsync(CmsRefreshToken token) => throw new NotSupportedException();
        public Task<CmsRefreshToken?> GetActiveRefreshTokenAsync(string tokenHash) => throw new NotSupportedException();
        public Task RevokeAllUserRefreshTokensAsync(Guid userId) => throw new NotSupportedException();
        public Task AddOtpAsync(CmsOtp otp) => throw new NotSupportedException();
        public Task<CmsOtp?> GetActiveOtpAsync(Guid userId, string code, string purpose) => throw new NotSupportedException();
        public Task SaveChangesAsync() => Task.CompletedTask;
    }
}
