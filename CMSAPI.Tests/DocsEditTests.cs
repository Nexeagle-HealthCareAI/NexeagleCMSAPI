#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using CMSAPI.Data;
using CMSAPI.Data.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

// Word and Excel files edited in the CMS come back as the next version of the same document, never
// over a version someone else saved meanwhile.
public class DocsEditTests
{
    private static readonly Guid Asha = Guid.NewGuid();
    private static DocsActor Editor => new DocsActor { UserId = Asha, CanEdit = true };
    private static readonly byte[] Zip = { 0x50, 0x4B, 0x03, 0x04, 1, 2, 3 };

    [Fact]
    public async Task Save_KeepsTheEditAsTheNextVersion()
    {
        var (db, docs, store) = New();
        var id = await UploadAsync(docs, "budget.xlsx", "v1");

        var saved = await docs.SaveEditedFileAsync(Editor, id, new MemoryStream(Zip), Zip.Length, 1, "Edited in the CMS");
        Assert.True(saved.Ok, saved.Message);
        Assert.Equal(2, saved.Data!.VersionNumber);

        var doc = await db.WorkDocuments.SingleAsync(d => d.DocumentId == id);
        Assert.Equal("budget.xlsx", doc.Name);
        Assert.Equal(Zip, store.Saved[doc.StorageKey!]);
        Assert.Single(await db.DocVersions.Where(v => v.DocumentId == id).ToListAsync());
        Assert.Contains(await db.DocAccessLogs.Where(l => l.DocumentId == id).ToListAsync(), l => l.Action == "edit" && l.Detail == "Edited in the CMS");
    }

    [Fact]
    public async Task Save_RefusesWhenSomeoneSavedMeanwhile()
    {
        var (db, docs, _) = New();
        var id = await UploadAsync(docs, "report.docx", "v1");
        Assert.True((await docs.SaveEditedFileAsync(Editor, id, new MemoryStream(Zip), Zip.Length, 1, null)).Ok);

        var late = await docs.SaveEditedFileAsync(Editor, id, new MemoryStream(Zip), Zip.Length, 1, null);
        Assert.Equal(409, late.Status);
        Assert.Contains("version 2", late.Message);
        Assert.Equal(2, (await db.WorkDocuments.SingleAsync(d => d.DocumentId == id)).VersionNumber);
    }

    [Fact]
    public async Task Save_OnlyForEditorsAndOnlyWordOrExcel()
    {
        var (_, docs, _) = New();
        var deck = await UploadAsync(docs, "pitch.pptx", "x");
        var word = await UploadAsync(docs, "report.docx", "x");

        Assert.Equal(400, (await docs.SaveEditedFileAsync(Editor, deck, new MemoryStream(Zip), Zip.Length, 1, null)).Status);
        Assert.Equal(403, (await docs.SaveEditedFileAsync(new DocsActor { UserId = Asha }, word, new MemoryStream(Zip), Zip.Length, 1, null)).Status);
        Assert.Equal(404, (await docs.SaveEditedFileAsync(Editor, Guid.NewGuid(), new MemoryStream(Zip), Zip.Length, 1, null)).Status);
    }

    [Fact]
    public void Rules_WhatCanBeEditedAndWhatLooksLikeAnOfficeFile()
    {
        Assert.True(DocsRules.EditableInCms("Budget.XLSX"));
        Assert.True(DocsRules.EditableInCms("report.docx"));
        Assert.False(DocsRules.EditableInCms("old.doc"));
        Assert.False(DocsRules.EditableInCms("pitch.pptx"));
        Assert.True(DocsRules.LooksLikeOfficeFile(Zip));
        Assert.False(DocsRules.LooksLikeOfficeFile(Encoding.UTF8.GetBytes("<html>")));
        Assert.False(DocsRules.LooksLikeOfficeFile(new byte[] { 0x50 }));
    }

    private static async Task<Guid> UploadAsync(DocsService docs, string name, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        var r = await docs.UploadAsync(Editor, null, name, "application/octet-stream", bytes.Length, new MemoryStream(bytes));
        Assert.True(r.Ok, r.Message);
        return r.Data!.DocumentId;
    }

    private static (CmsDbContext, DocsService, MemoryStore) New()
    {
        var db = new CmsDbContext(new DbContextOptionsBuilder<CmsDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var store = new MemoryStore();
        return (db, new DocsService(db, store), store);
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
}
