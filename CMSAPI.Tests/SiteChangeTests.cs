#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using CMSAPI.Application.Services;
using CMSAPI.Data;
using CMSAPI.Data.Website;
using CMSAPI.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Moq;
using Xunit;

// Manage Website → Log (script 66): every change that went live is written with its text before and after, automatic
// changes are limited per day, Undo puts the earlier text back, IndexNow is told, and two weeks on the page's Search
// Console figures say whether it did better.
public class SiteChangeTests
{
    private DateTime _now = new(2027, 1, 5, 6, 0, 0, DateTimeKind.Utc);   // 11:30 IST

    private sealed record World(CmsDbContext Db, WebsiteService Site, ChangeLogService Log, Mock<ISeoMonitorService> Seo);

    private World Make()
    {
        var db = new CmsDbContext(new DbContextOptionsBuilder<CmsDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var cache = new MemoryCache(new MemoryCacheOptions());
        var config = new ConfigurationBuilder().Build();
        var seo = new Mock<ISeoMonitorService>();
        seo.Setup(s => s.PingIndexNowAsync(It.IsAny<string>(), It.IsAny<IReadOnlyList<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string site, IReadOnlyList<string> paths, CancellationToken _) => (true, $"Sent {paths.Count} page(s) to IndexNow."));
        return new World(db, new WebsiteService(db, null!, null!, cache, config, () => _now), new ChangeLogService(db, cache, config, null, seo.Object, () => _now), seo);
    }

    private static readonly WebsiteActor Person = new() { Name = "Tasquil", CanEdit = true, CanPublish = true };
    private static readonly WebsiteActor Claude = new() { Name = "Tasquil (via Claude)", CanEdit = true, CanPublish = true, Automatic = true };
    private const string P = "/specialties/urology/purnea-bihar";

    private async Task<SiteChange> Live(World w, WebsiteActor who, string title, string? note = "From the searches")
    {
        Assert.True((await w.Site.SaveDraftAsync(who, new PageTextSave { Site = "doctordekho", Path = P, Title = title, Note = note })).Ok);
        var r = await w.Site.ApplyDraftAsync(who, new PageTextRef { Site = "doctordekho", Path = P });
        Assert.True(r.Ok, r.Message);
        return await w.Db.SiteChanges.OrderByDescending(c => c.CreatedAt).FirstAsync();
    }

    [Fact]
    public void Verdicts_and_the_weeks_compared()
    {
        PageStat S(long imp, long clicks, decimal? pos) => new() { Impressions = imp, Clicks = clicks, Position = pos };
        Assert.Equal("too-little", ChangeRules.Verdict(S(10, 0, 9), S(20, 1, 4)));
        Assert.Equal("better", ChangeRules.Verdict(S(200, 4, 11.2m), S(260, 6, 8.9m)));
        Assert.Equal("worse", ChangeRules.Verdict(S(200, 8, 6.0m), S(180, 7, 8.0m)));
        Assert.Equal("better", ChangeRules.Verdict(S(200, 8, 7.0m), S(220, 14, 6.8m)));    // same place, many more clicks
        Assert.Equal("same", ChangeRules.Verdict(S(200, 8, 7.0m), S(210, 9, 6.6m)));
        var w = ChangeRules.Windows(_now);   // changed on 5 Jan (IST)
        Assert.Equal(new DateOnly(2026, 12, 26), w.BeforeFrom);
        Assert.Equal(new DateOnly(2027, 1, 1), w.BeforeTo);
        Assert.Equal(new DateOnly(2027, 1, 9), w.AfterFrom);
        Assert.Equal(new DateOnly(2027, 1, 15), w.AfterTo);
        Assert.Equal(new DateOnly(2027, 1, 18), w.MeasureOn);
    }

    [Fact]
    public void What_changed_in_words()
    {
        var before = new PageSnapshot { Title = "Urologists in Purnia", FaqJson = WebsiteRules.WriteFaq(new() { new FaqItem { Q = "Where?", A = "Line Bazar" } }) };
        var after = new PageSnapshot { Title = "Urologists in Purnia, Bihar", FaqJson = before.FaqJson, LinksJson = WebsiteRules.WriteLinks(new() { new PageLink { Text = "Kidney stones", Path = "/conditions/kidney-stones/purnea-bihar" } }) };
        var d = ChangeRules.Describe(before, after);
        Assert.Contains("Title: Urologists in Purnia → Urologists in Purnia, Bihar", d);
        Assert.Contains(d, x => x.StartsWith("Links: added Kidney stones"));
        Assert.DoesNotContain(d, x => x.StartsWith("Questions"));
    }

    [Fact]
    public async Task Putting_text_live_writes_the_log_with_before_and_after()
    {
        var w = Make();
        var first = await Live(w, Person, "Urologists in Purnia");
        Assert.Equal("page-text", first.Kind);
        Assert.False(first.Automatic);
        Assert.True(ChangeRules.Read(first.BeforeJson)!.Empty);
        Assert.Equal("Urologists in Purnia", ChangeRules.Read(first.AfterJson)!.Title);
        Assert.Equal("From the searches", first.Why);

        _now = _now.AddHours(1);
        var second = await Live(w, Claude, "Urologists in Purnia, Bihar");
        Assert.True(second.Automatic);
        Assert.Equal("Urologists in Purnia", ChangeRules.Read(second.BeforeJson)!.Title);

        var list = (await w.Log.ListAsync("doctordekho", 30)).Data!;
        Assert.Equal(1, list.AutomaticToday);
        Assert.Equal(2, list.Items.Count);
        Assert.True(list.Items[0].CanUndo);
        Assert.False(list.Items[1].CanUndo);   // the page changed again since
        Assert.Contains("newer change", list.Items[1].UndoNote);
    }

    [Fact]
    public async Task Automatic_changes_stop_at_the_daily_limit_but_people_do_not()
    {
        var w = Make();
        for (var i = 0; i < ChangeRules.DailyLimit; i++)
            w.Db.SiteChanges.Add(new SiteChange { ChangeId = Guid.NewGuid(), Site = "doctordekho", Kind = "page-text", Path = "/p" + i, Title = "x", ByName = "C", Automatic = true, CreatedAt = _now.AddMinutes(-i) });
        // Yesterday's (India time) do not count.
        w.Db.SiteChanges.Add(new SiteChange { ChangeId = Guid.NewGuid(), Site = "doctordekho", Kind = "page-text", Path = "/old", Title = "x", ByName = "C", Automatic = true, CreatedAt = new DateTime(2027, 1, 4, 18, 0, 0, DateTimeKind.Utc) });
        await w.Db.SaveChangesAsync();
        await w.Site.SaveDraftAsync(Claude, new PageTextSave { Site = "doctordekho", Path = P, Title = "Urologists in Purnia" });
        var r = await w.Site.ApplyDraftAsync(Claude, new PageTextRef { Site = "doctordekho", Path = P });
        Assert.Equal(429, r.Status);
        Assert.NotNull((await w.Site.PageTextAsync("doctordekho", P)).Data!.Draft);   // the draft stays
        Assert.True((await w.Site.ApplyDraftAsync(Person, new PageTextRef { Site = "doctordekho", Path = P })).Ok);
        // Nexeagle has its own allowance.
        await w.Site.SaveDraftAsync(Claude, new PageTextSave { Site = "nexeagle", Path = "/solutions/1hms", Title = "1HMS hospital software" });
        Assert.True((await w.Site.ApplyDraftAsync(Claude, new PageTextRef { Site = "nexeagle", Path = "/solutions/1hms" })).Ok);
    }

    [Fact]
    public async Task Undo_puts_the_earlier_text_back()
    {
        var w = Make();
        await Live(w, Person, "Urologists in Purnia");
        _now = _now.AddHours(1);
        var change = await Live(w, Claude, "A worse title");
        var r = await w.Log.UndoAsync(Person, change.ChangeId);
        Assert.True(r.Ok, r.Message);
        var page = (await w.Site.PageTextAsync("doctordekho", P)).Data!;
        Assert.Equal("Urologists in Purnia", page.Title);
        Assert.Equal("Urologists in Purnia", (await w.Site.PublicPageTextsAsync("doctordekho")).Single().Title);   // the public copy is fresh
        Assert.NotNull((await w.Db.SiteChanges.FindAsync(change.ChangeId))!.UndoneAt);
        Assert.Equal(409, (await w.Log.UndoAsync(Person, change.ChangeId)).Status);   // only once
        Assert.Equal(403, (await w.Log.UndoAsync(new WebsiteActor { Name = "E", CanEdit = true }, change.ChangeId)).Status);
    }

    [Fact]
    public async Task Undoing_the_first_text_returns_the_page_to_its_own()
    {
        var w = Make();
        var change = await Live(w, Person, "Urologists in Purnia");
        Assert.True((await w.Log.UndoAsync(Person, change.ChangeId)).Ok);
        Assert.Empty(await w.Site.PublicPageTextsAsync("doctordekho"));
        var pr = new SiteChange { ChangeId = Guid.NewGuid(), Site = "doctordekho", Kind = "pull-request", Title = "Code", ByName = "A", PullNumber = 4, CreatedAt = _now };
        w.Db.SiteChanges.Add(pr);
        await w.Db.SaveChangesAsync();
        Assert.Contains("Roll back", (await w.Log.UndoAsync(Person, pr.ChangeId)).Message);
    }

    [Fact]
    public async Task IndexNow_is_told_after_ten_minutes_and_the_effect_is_measured_two_weeks_on()
    {
        var w = Make();
        var change = await Live(w, Claude, "Urologists in Purnia");
        Assert.Equal(0, await w.Log.WorkAsync());   // too soon: the site refreshes CMS text every five minutes
        _now = _now.AddMinutes(11);
        await w.Log.WorkAsync();
        w.Seo.Verify(s => s.PingIndexNowAsync("doctordekho", It.Is<IReadOnlyList<string>>(p => p.Single() == P), It.IsAny<CancellationToken>()), Times.Once);
        Assert.StartsWith("Sent 1", (await w.Db.SiteChanges.FindAsync(change.ChangeId))!.IndexNowNote);

        // Search Console: the week before at position 11, the week after at 8.
        var kw = new Keyword { KeywordId = Guid.NewGuid(), Site = "doctordekho", Text = "urologist purnia", Normalized = "urologist purnia" };
        w.Db.Keywords.Add(kw);
        long id = 1;
        foreach (var d in Enumerable.Range(0, 7))
        {
            w.Db.KeywordObservations.Add(new KeywordObservation { ObservationId = id++, KeywordId = kw.KeywordId, Source = "gsc", Day = new DateOnly(2026, 12, 26).AddDays(d), Impressions = 30, Clicks = 1, Position = 11m, Page = "https://doctordekho.nexeagle.com" + P });
            w.Db.KeywordObservations.Add(new KeywordObservation { ObservationId = id++, KeywordId = kw.KeywordId, Source = "gsc", Day = new DateOnly(2027, 1, 9).AddDays(d), Impressions = 40, Clicks = 2, Position = 8m, Page = "https://doctordekho.nexeagle.com" + P });
        }
        await w.Db.SaveChangesAsync();
        _now = new DateTime(2027, 1, 17, 6, 0, 0, DateTimeKind.Utc);
        await w.Log.WorkAsync();
        Assert.Null((await w.Db.SiteChanges.FindAsync(change.ChangeId))!.Verdict);   // the second week's figures are not all in
        _now = new DateTime(2027, 1, 18, 6, 0, 0, DateTimeKind.Utc);
        await w.Log.WorkAsync();
        var measured = (await w.Db.SiteChanges.FindAsync(change.ChangeId))!;
        Assert.Equal("better", measured.Verdict);
        Assert.Equal(210, measured.BeforeImpressions);
        Assert.Equal(8.0m, measured.AfterPosition);
    }

    [Fact]
    public async Task Today_flags_a_change_that_did_worse()
    {
        var w = Make();
        w.Db.SiteChanges.Add(new SiteChange { ChangeId = Guid.NewGuid(), Site = "doctordekho", Kind = "page-text", Path = P, Title = "Page text", ByName = "Claude", Automatic = true,
            Verdict = "worse", BeforePosition = 6, AfterPosition = 9, BeforeClicks = 10, AfterClicks = 4, MeasuredAt = _now.AddDays(-1), CreatedAt = _now.AddDays(-14) });
        await w.Db.SaveChangesAsync();
        var t = Assert.Single(await w.Log.TasksAsync("doctordekho"));
        Assert.Equal("change-worse", t.Kind);
        Assert.Contains("undo", t.Action, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Claude_reads_the_log_and_undoes_with_publish()
    {
        var w = Make();
        var change = await Live(w, Claude, "Urologists in Purnia");
        var tools = new ChangeTools(w.Log);
        var viewer = new ConnectedUser { UserId = Guid.NewGuid(), FullName = "V", Permissions = new HashSet<string> { "website.view" } };
        var publisher = new ConnectedUser { UserId = Guid.NewGuid(), FullName = "Md Tasquil Noori", Permissions = new HashSet<string> { "website.view", "website.edit", "website.publish" } };
        Assert.Equal(new[] { "site_changes" }, tools.List(viewer).Select(t => t.Name));
        JsonElement A(object o) => JsonSerializer.SerializeToElement(o);
        var log = await tools.CallAsync(viewer, "site_changes", A(new { site = "doctordekho" }));
        Assert.Contains("automatic changes today: 1 of 10", log.Text);
        Assert.Contains("Title: (none) → Urologists in Purnia", log.Text);
        Assert.True((await tools.CallAsync(viewer, "site_change_undo", A(new { change_id = change.ChangeId.ToString() }))).IsError);
        var undo = await tools.CallAsync(publisher, "site_change_undo", A(new { change_id = change.ChangeId.ToString() }));
        Assert.False(undo.IsError, undo.Text);
        Assert.True((await w.Db.SiteChanges.SingleAsync(c => c.Kind == "undo")).Automatic);
    }
}
