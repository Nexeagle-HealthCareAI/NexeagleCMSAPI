#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using CMSAPI.Application.Services;
using CMSAPI.Data;
using CMSAPI.Data.Marketing;
using CMSAPI.Data.WhatsApp;
using CMSAPI.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Xunit;

// The 1,000-doctor drive (script 60): link codes per platform and post, a JOIN on WhatsApp becomes one join with a
// sales lead and waits for a person (the reply to JOIN goes out only when written and the auto-replies are on), the
// website form with the drive's tag counts too, and the counter reads demo and live from the lead's stage.
public class DoctorDriveTests
{
    private static readonly DateTime Now = new(2027, 1, 11, 14, 0, 0, DateTimeKind.Utc);

    private sealed class Meta : IWaMeta
    {
        public List<JsonObject> Sent { get; } = new();
        public bool IsConfigured => true;
        public Task<string> SendAsync(JsonObject message, CancellationToken ct = default) { Sent.Add(message); return Task.FromResult("wamid.out" + Sent.Count); }
        public Task<string> UploadMediaAsync(byte[] data, string mime, string fileName, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WaMediaFile> DownloadMediaAsync(string mediaId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<string> UploadSampleAsync(byte[] data, string mime, string fileName, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WaMetaTemplate> CreateTemplateAsync(JsonObject template, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<List<WaMetaTemplate>> ListTemplatesAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteTemplateAsync(string name, string? metaTemplateId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<JsonObject> GetProfileAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task UpdateProfileAsync(JsonObject profile, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<JsonObject> GetNumberAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<List<WaPricePoint>> PricingAsync(DateTime fromUtc, DateTime toUtc, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Dictionary<string, string>> AccountNumbersAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Dictionary<string, string>> SubscribedAppsAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task SubscribeAppAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<JsonObject> WebhookConfigurationAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task SetWebhookAsync(string url, string verifyToken, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private const string Reply = "Namaste Doctor, thank you for joining NexEagle's 1,000-doctor drive.";

    private static (CmsDbContext Db, Meta Meta, WaAutoService Auto, DriveService Drive) World(bool on = true, string? reply = Reply)
    {
        var db = new CmsDbContext(new DbContextOptionsBuilder<CmsDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        db.WaAutoRules.Add(new WaAutoRulesRow { RulesId = 1, IsOn = on, WelcomeText = "Welcome to NexEagle.", DriveText = reply, MaxPerDay = 3, UpdatedAt = Now });
        db.DriveSettings.Add(new DriveSettings { SettingsId = 1, WaNumber = "919800000000", PageUrl = "https://nexeagle.com/1000-doctors", Target = 1000, UpdatedAt = Now });
        db.SaveChanges();
        var meta = new Meta();
        return (db, meta, new WaAutoService(db, meta, () => Now), new DriveService(db, () => Now));
    }

    private static readonly DriveActor Editor = new() { UserId = Guid.NewGuid(), Name = "Md Tasquil Noori", CanEdit = true };

    private static WaContact Writes(CmsDbContext db, string text, string phone = "919000000001", WaContact? to = null)
    {
        var at = Now.AddMinutes(-1);
        var c = to ?? new WaContact { ContactId = Guid.NewGuid(), Phone = phone, ProfileName = "Dr A (example)", Source = "Inbound", CreatedAt = at, UpdatedAt = at };
        if (to == null) db.WaContacts.Add(c);
        c.LastInboundAt = at;
        db.WaMessages.Add(new WaMessage { MessageId = Guid.NewGuid(), ContactId = c.ContactId, Direction = "In", Type = "text", Body = text, Status = "received", CreatedAt = at });
        return c;
    }

    [Fact]
    public void Codes_links_and_JOIN_messages()
    {
        Assert.Equal("LI-0111", DriveRules.MakeCode("linkedin", new DateOnly(2027, 1, 11), null, Array.Empty<string>()));
        Assert.Equal("LI-0111B", DriveRules.MakeCode("linkedin", new DateOnly(2027, 1, 11), null, new[] { "LI-0111" }));
        Assert.Equal("YT-CHAN", DriveRules.MakeCode("youtube", null, "channel description", Array.Empty<string>()));
        Assert.Equal("https://wa.me/919800000000?text=JOIN%20LI-0111", DriveRules.WhatsAppLink("98000 00000", "LI-0111"));
        Assert.Null(DriveRules.WhatsAppLink("12345", "LI-0111"));
        Assert.Equal("https://nexeagle.com/1000-doctors?utm_source=linkedin&utm_medium=social&utm_campaign=1000-doctors&utm_content=LI-0111",
            DriveRules.PageLink("https://nexeagle.com/1000-doctors", "linkedin", "LI-0111"));
        Assert.Null(DriveRules.PageLink("http://nexeagle.com", "linkedin", "LI-0111"));
        Assert.Equal((true, "LI-0111"), DriveRules.ReadJoin("JOIN LI-0111"));
        Assert.Equal((true, "WA-0111"), DriveRules.ReadJoin("  join wa-0111 please"));
        Assert.Equal((true, (string?)null), DriveRules.ReadJoin("Join"));
        Assert.False(DriveRules.ReadJoin("Can I joining?").IsJoin);
        Assert.False(DriveRules.ReadJoin("hello").IsJoin);
        Assert.Equal("linkedin", DriveRules.PlatformOfCode("LI-9999"));
        Assert.Null(DriveRules.PlatformOfCode("ZZ-9999"));
    }

    [Fact]
    public async Task A_JOIN_on_WhatsApp_is_one_join_with_a_lead_and_the_reply_once()
    {
        var (db, meta, auto, drive) = World();
        var link = await drive.CreateLinkAsync(Editor, new DriveLinkSave { Platform = "linkedin", Label = "Profile" });
        Assert.True(link.Ok, link.Message);
        var c = Writes(db, "JOIN " + link.Data!.Code);
        await db.SaveChangesAsync();

        await auto.RunAsync(CancellationToken.None);

        var join = Assert.Single(db.DriveJoins);
        Assert.Equal("linkedin", join.Platform);
        Assert.Equal(link.Data.Code, join.Code);
        var lead = db.CmsSalesLeads.Single(l => l.LeadId == join.LeadId);
        Assert.Equal("CLINIC", lead.FacilityType);
        Assert.Equal("1000-doctors", lead.UtmCampaign);
        Assert.Equal("+919000000001", lead.Mobile);
        Assert.Equal(lead.LeadId, c.LeadId);
        Assert.Contains("doctor-drive", c.Tags);
        Assert.True(c.NeedsPerson);
        Assert.Contains("1,000-doctor drive", c.NeedsPersonReason);
        Assert.Equal(Reply, meta.Sent.Single()["text"]!["body"]!.GetValue<string>());
        Assert.Equal("join", db.WaAutoLogs.Single().Intent);

        // JOIN again: no second join or lead, no second reply.
        Writes(db, "JOIN " + link.Data.Code, to: c);
        await db.SaveChangesAsync();
        await auto.RunAsync(CancellationToken.None);
        Assert.Single(db.DriveJoins);
        Assert.Single(db.CmsSalesLeads);
        Assert.Single(meta.Sent);

        var links = await drive.LinksAsync();
        Assert.Equal(1, links.Single().Joined);
    }

    [Fact]
    public async Task No_reply_is_sent_while_the_text_is_empty_or_auto_replies_are_off_but_the_join_counts()
    {
        var (db, meta, auto, _) = World(on: true, reply: null);
        Writes(db, "JOIN XX-0000");
        await db.SaveChangesAsync();
        await auto.RunAsync(CancellationToken.None);
        Assert.Empty(meta.Sent);
        Assert.Single(db.DriveJoins);

        var (db2, meta2, auto2, _) = World(on: false);
        Writes(db2, "JOIN");
        await db2.SaveChangesAsync();
        await auto2.RunAsync(CancellationToken.None);
        Assert.Empty(meta2.Sent);
        Assert.Null(db2.DriveJoins.Single().Platform);
    }

    [Fact]
    public async Task The_counter_reads_demo_and_live_from_the_lead_and_links_need_the_settings()
    {
        var (db, _, auto, drive) = World();
        Writes(db, "JOIN WA-0111", "919000000001");
        Writes(db, "JOIN LI-0111", "919000000002");
        Writes(db, "JOIN LI-0111", "919000000003");
        await db.SaveChangesAsync();
        await auto.RunAsync(CancellationToken.None);
        var leads = db.CmsSalesLeads.OrderBy(l => l.Mobile).ToList();
        leads[1].Stage = LeadStages.DemoBooked;
        leads[2].Stage = LeadStages.Live;
        leads[2].State = "Bihar";
        await db.SaveChangesAsync();

        var o = await drive.OverviewAsync();
        Assert.Equal(3, o.Joined);
        Assert.Equal(2, o.Demo);
        Assert.Equal(1, o.Live);
        Assert.Equal(1000, o.Target);
        var li = o.Platforms.Single(p => p.Key == "linkedin");
        Assert.Equal(2, li.Joined);
        Assert.Equal(1, li.Live);
        Assert.Equal("Bihar", o.States.Single().Label);
        Assert.Equal(2, o.NoState);
        Assert.Contains(o.Latest, j => j.Stage == "Live");
        // Joiners are Doctor Dekho leads; one who also wants NexMarket counts under both (MARKETING-37).
        Assert.Equal(new[] { "1HMS", "1Rad", "Doctor Dekho", "NexMarket" }, o.Products.Select(p => p.Key).ToArray());
        Assert.Equal(3, o.Products.Single(p => p.Key == "Doctor Dekho").Joined);
        leads[2].Products = "Doctor Dekho, NexMarket";
        await db.SaveChangesAsync();
        var nm = (await drive.OverviewAsync()).Products.Single(p => p.Key == "NexMarket");
        Assert.Equal((1, 1), (nm.Joined, nm.Live));

        Assert.False((await drive.CreateLinkAsync(new DriveActor { Name = "x" }, new DriveLinkSave { Platform = "linkedin", Label = "x" })).Ok);
        Assert.False((await drive.CreateLinkAsync(Editor, new DriveLinkSave { Platform = "linkedin" })).Ok);
        Assert.False((await drive.SaveSettingsAsync(Editor, new DriveSettingsSave { WaNumber = "123", PageUrl = "https://nexeagle.com/1000-doctors" })).Ok);
        Assert.False((await drive.SaveSettingsAsync(Editor, new DriveSettingsSave { WaNumber = "9800000000", PageUrl = "http://nexeagle.com" })).Ok);
        var saved = await drive.SaveSettingsAsync(Editor, new DriveSettingsSave { WaNumber = "98000 00000", PageUrl = "https://nexeagle.com/1000-doctors" });
        Assert.Equal("919800000000", saved.Data!.WaNumber);
        Assert.Equal(Reply, saved.Data.JoinReply);
        var page = await drive.CreateLinkAsync(Editor, new DriveLinkSave { Platform = "youtube", Label = "channel description", Opens = "page" });
        Assert.Contains("utm_content=YT-CHAN", page.Data!.Url);
    }

    [Fact]
    public async Task A_planner_post_gives_the_link_its_day_and_Claude_can_read_but_not_message()
    {
        var (db, _, _, drive) = World();
        var piece = new KeywordContent { ContentId = Guid.NewGuid(), Site = "nexeagle", Kind = "social", Title = "The 1,000-doctor drive", Stage = "writing", Languages = "en", CreatedAt = Now, UpdatedAt = Now };
        db.KeywordContent.Add(piece);
        db.ContentChannels.Add(new ContentChannel { ChannelId = Guid.NewGuid(), ContentId = piece.ContentId, Platform = "linkedin", ScheduledAt = new DateTime(2027, 1, 11, 5, 0, 0, DateTimeKind.Utc), Mode = "hand", Status = "draft", UpdatedAt = Now });
        await db.SaveChangesAsync();
        var r = await drive.CreateLinkAsync(Editor, new DriveLinkSave { Platform = "linkedin", ContentId = piece.ContentId });
        Assert.Equal("LI-0111", r.Data!.Code);
        Assert.Equal("The 1,000-doctor drive", r.Data.PieceTitle);

        var tools = new DriveTools(drive);
        var u = new ConnectedUser { UserId = Guid.NewGuid(), FullName = "Md Tasquil Noori", Permissions = new HashSet<string> { "keywords.view" } };
        Assert.Equal(new[] { "drive_overview", "drive_links" }, tools.List(u).Select(t => t.Name));
        var list = await tools.CallAsync(u, "drive_links", System.Text.Json.JsonSerializer.SerializeToElement(new { }));
        Assert.Contains("LI-0111", list.Text);
        Assert.DoesNotContain(tools.List(new ConnectedUser { Permissions = new HashSet<string> { "keywords.view", "keywords.edit" } }).Select(t => t.Name), n => n.Contains("send") || n.Contains("message"));
    }
}
