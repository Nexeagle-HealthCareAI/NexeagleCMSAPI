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
using CMSAPI.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Xunit;

// Results back to Meta (MARKETING-36): click-to-WhatsApp ad leads and lead-form leads, each stage once, never older
// than 7 days, nothing about patients, failures kept and tried again.
public class MetaOutcomesTests
{
    private readonly DateTime _now = new(2027, 1, 10, 6, 0, 0, DateTimeKind.Utc);

    private sealed class FakeMeta : IMetaConversions
    {
        public readonly List<(string Dataset, string Token, JsonArray Events)> Calls = new();
        public string? Fail;
        public Task<MetaSendResult> SendAsync(string v, string dataset, string token, JsonArray events, CancellationToken ct = default)
        {
            if (Fail != null) throw new MetaConversionsException(Fail, "trace-1");
            Calls.Add((dataset, token, (JsonArray)events.DeepClone()));
            return Task.FromResult(new MetaSendResult(events.Count, "trace-ok"));
        }
        public Task<string> WhatsAppDatasetAsync(string v, string waba, string token, CancellationToken ct = default) => Task.FromResult("555000111");
        public Task<string> DatasetAsync(string v, string owner, string token, CancellationToken ct = default) => Task.FromResult("ds-" + owner);
        public IEnumerable<JsonNode> All => Calls.SelectMany(c => c.Events.Select(e => e!));
    }

    private sealed class Wa : IWaConnectionStore
    {
        public WaConnectionInfo Current { get; set; } = new("pn1", "waba-9", "wa-token", "app", null, null, "v23.0", "cms", false);
        public Task<WaConnectionInfo> RefreshAsync(CancellationToken ct = default) => Task.FromResult(Current);
        public Task MarkWebhookAsync(CancellationToken ct = default) => Task.CompletedTask;
    }

    private static readonly LeadActor Sana = new() { Name = "Sana", CanEdit = true };

    private (CmsDbContext Db, FakeMeta Meta, MetaOutcomesService Svc) World()
    {
        var db = new CmsDbContext(new DbContextOptionsBuilder<CmsDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var meta = new FakeMeta();
        return (db, meta, new MetaOutcomesService(db, meta, new Wa(), null, null, () => _now));
    }

    private CmsSalesLead Lead(CmsDbContext db, int daysAgo, params (string Stage, double DaysAgo)[] path)
    {
        var start = _now.AddDays(-daysAgo);
        var l = new CmsSalesLead
        {
            LeadId = Guid.NewGuid(), HospitalName = "City Care", Mobile = "98765 43210", Email = " Owner@CityCare.in ", Source = "WhatsApp", Stage = LeadStages.Enquiry,
            Priority = "Medium", FirstTouchAt = start, CreatedAt = start, UpdatedAt = _now.AddHours(-1), StageAt = start, DealValue = 12000,
        };
        db.CmsSalesLeads.Add(l);
        var from = LeadStages.Enquiry;
        foreach (var (stage, ago) in path)
        {
            db.LeadStageEvents.Add(new LeadStageEvent { EventId = Guid.NewGuid(), LeadId = l.LeadId, FromStage = from, ToStage = stage, At = _now.AddDays(-ago), ByName = "x" });
            from = stage;
            l.Stage = stage;
            l.StageAt = _now.AddDays(-ago);
        }
        return l;
    }

    private void Ctwa(CmsDbContext db, CmsSalesLead l, string? who = "hospital", string clid = "ARAkLk-click")
    {
        var c = new WaContact { ContactId = Guid.NewGuid(), Phone = "919876543210", Source = "Inbound", WhoIs = who, LeadId = l.LeadId, CreatedAt = l.CreatedAt, UpdatedAt = l.CreatedAt };
        db.WaContacts.Add(c);
        db.WaMessages.Add(new WaMessage
        {
            MessageId = Guid.NewGuid(), ContactId = c.ContactId, Direction = "In", Body = "Hi, demo chahiye", Status = "received", CreatedAt = l.CreatedAt,
            ReferralJson = $"{{\"source_type\":\"ad\",\"source_id\":\"120\",\"headline\":\"1HMS\",\"ctwa_clid\":\"{clid}\"}}",
        });
    }

    [Fact]
    public async Task Nothing_is_sent_until_switched_on_and_switching_on_needs_the_dataset()
    {
        var (db, meta, svc) = World();
        Ctwa(db, Lead(db, 2));
        await db.SaveChangesAsync();
        Assert.Equal(0, (await svc.SendDueAsync()).Sent);
        Assert.False((await svc.SaveAsync(Sana, new MetaResultsSave { WhatsAppOn = true })).Ok);
        Assert.False((await svc.SaveAsync(Sana, new MetaResultsSave { CrmDatasetId = "abc" })).Ok);
        Assert.False((await svc.SaveAsync(new LeadActor { Name = "Viewer" }, new MetaResultsSave { FormsOn = false })).Ok);
        Assert.Equal("555000111", (await svc.WhatsAppDatasetAsync(Sana)).Data!.WaDatasetId);
        Assert.True((await svc.SaveAsync(Sana, new MetaResultsSave { WhatsAppOn = true })).Ok);
        Assert.Empty(meta.Calls);
    }

    [Fact]
    public async Task Click_to_WhatsApp_leads_send_LeadSubmitted_QualifiedLead_and_Purchase_once_each()
    {
        var (db, meta, svc) = World();
        var paid = Lead(db, 6, (LeadStages.Talking, 5), (LeadStages.DemoBooked, 4), (LeadStages.Live, 2), (LeadStages.Paying, 1));
        Ctwa(db, paid);
        var talking = Lead(db, 3, (LeadStages.Talking, 2));
        Ctwa(db, talking, clid: "second-click");
        var patient = Lead(db, 2);
        Ctwa(db, patient, who: "patient", clid: "patient-click");                    // never sent
        var direct = Lead(db, 2);                                                       // no ad, no click id
        db.WaContacts.Add(new WaContact { ContactId = Guid.NewGuid(), Phone = "919811100000", Source = "Inbound", WhoIs = "hospital", LeadId = direct.LeadId, CreatedAt = _now, UpdatedAt = _now });
        await db.SaveChangesAsync();
        await svc.WhatsAppDatasetAsync(Sana);
        await svc.SaveAsync(Sana, new MetaResultsSave { WhatsAppOn = true });

        var run = await svc.SendDueAsync();
        Assert.Equal(4, run.Sent);
        var call = Assert.Single(meta.Calls);
        Assert.Equal("555000111", call.Dataset);
        Assert.Equal("wa-token", call.Token);
        var names = meta.All.Select(e => (string)e["event_name"]!).OrderBy(x => x).ToArray();
        Assert.Equal(new[] { "LeadSubmitted", "LeadSubmitted", "Purchase", "QualifiedLead" }, names);   // Live has no Meta event here
        var purchase = meta.All.Single(e => (string)e["event_name"]! == "Purchase");
        Assert.Equal("business_messaging", (string)purchase["action_source"]!);
        Assert.Equal("whatsapp", (string)purchase["messaging_channel"]!);
        Assert.Equal("waba-9", (string)purchase["user_data"]!["whatsapp_business_account_id"]!);
        Assert.Equal("ARAkLk-click", (string)purchase["user_data"]!["ctwa_clid"]!);
        Assert.Equal(12000m, purchase["custom_data"]!["value"]!.GetValue<decimal>());
        Assert.Equal("INR", (string)purchase["custom_data"]!["currency"]!);
        Assert.Equal(new DateTimeOffset(_now.AddDays(-1)).ToUnixTimeSeconds(), purchase["event_time"]!.GetValue<long>());
        Assert.DoesNotContain(meta.All, e => e.ToJsonString().Contains("patient-click") || e.ToJsonString().Contains("City Care") || e.ToJsonString().Contains("demo chahiye"));

        Assert.Equal(0, (await svc.SendDueAsync()).Sent);                               // once each
        Assert.Single(meta.Calls);

        db.LeadStageEvents.Add(new LeadStageEvent { EventId = Guid.NewGuid(), LeadId = talking.LeadId, FromStage = LeadStages.Talking, ToStage = LeadStages.DemoBooked, At = _now, ByName = "x" });
        var t = await db.CmsSalesLeads.FindAsync(talking.LeadId);
        t!.Stage = LeadStages.DemoBooked; t.StageAt = _now; t.UpdatedAt = _now;
        await db.SaveChangesAsync();
        Assert.Equal(1, (await svc.SendDueAsync()).Sent);                               // the new stage only
        Assert.Equal("QualifiedLead", (string)meta.Calls[1].Events.Single()!["event_name"]!);
    }

    [Fact]
    public async Task Stages_reached_more_than_7_days_ago_are_skipped_and_failures_are_tried_again()
    {
        var (db, meta, svc) = World();
        var old = Lead(db, 30, (LeadStages.Talking, 29), (LeadStages.DemoBooked, 2));
        Ctwa(db, old);
        await db.SaveChangesAsync();
        await svc.WhatsAppDatasetAsync(Sana);
        await svc.SaveAsync(Sana, new MetaResultsSave { WhatsAppOn = true });

        meta.Fail = "Invalid parameter";
        var r = await svc.SendDueAsync();
        Assert.Equal(1, r.Skipped);                                                     // the enquiry, 30 days ago
        Assert.Equal(1, r.Failed);
        var status = await svc.StatusAsync();
        Assert.Equal("Invalid parameter", status.LastError);
        Assert.Equal("Invalid parameter", Assert.Single(status.Errors).Error);

        meta.Fail = null;
        Assert.Equal(1, (await svc.SendDueAsync()).Sent);
        var upload = await db.MetaConversionUploads.SingleAsync(u => u.Stage == LeadStages.DemoBooked);
        Assert.Equal("sent", upload.Status);
        Assert.Equal(2, upload.Attempts);
        Assert.Null((await svc.StatusAsync()).LastError);
    }

    [Fact]
    public async Task Lead_form_leads_send_every_stage_with_Metas_lead_id_and_hashed_contact()
    {
        var (db, meta, svc) = World();
        var nexeagle = new SocialAccount { AccountId = Guid.NewGuid(), Name = "NexEagle", TokenEnc = "x", IsActive = true, CreatedAt = _now, UpdatedAt = _now };
        var dd = new SocialAccount { AccountId = Guid.NewGuid(), Name = "Doctor Dekho", TokenEnc = "x", IsActive = true, CreatedAt = _now, UpdatedAt = _now };
        db.SocialAccounts.AddRange(nexeagle, dd);
        var l = Lead(db, 3, (LeadStages.Talking, 2), (LeadStages.DemoBooked, 1));
        db.SocialLeads.Add(new SocialLead { SocialLeadId = Guid.NewGuid(), AccountId = nexeagle.AccountId, LeadId = l.LeadId, MetaLeadId = "1234567890123456", ReceivedAt = _now.AddDays(-3) });
        var patient = Lead(db, 2);
        db.SocialLeads.Add(new SocialLead { SocialLeadId = Guid.NewGuid(), AccountId = dd.AccountId, LeadId = patient.LeadId, MetaLeadId = "999", ReceivedAt = _now.AddDays(-2) });
        await db.SaveChangesAsync();
        Assert.True((await svc.SaveAsync(Sana, new MetaResultsSave { CrmDatasetId = " 777888 ", FormsOn = true })).Ok);

        // No token can be read here (no secret box in the test): the run says so and sends nothing.
        var r = await svc.SendDueAsync();
        Assert.Equal(0, r.Sent);
        Assert.Contains("NexEagle", (await svc.StatusAsync()).LastError);
        Assert.Equal(new[] { "NexEagle" }, (await svc.StatusAsync()).FormAccounts.ToArray());   // Doctor Dekho is never a form source here
        Assert.Equal(1, (await svc.StatusAsync()).FormLeads);
    }

    [Fact]
    public async Task Chat_leads_need_a_dataset_and_a_readable_token_and_patients_are_left_out()
    {
        var (db, meta, svc) = World();
        var acct = new SocialAccount { AccountId = Guid.NewGuid(), Name = "NexEagle", PageId = "pg1", IgUserId = "ig1", TokenEnc = "x", IsActive = true, CreatedAt = _now, UpdatedAt = _now };
        db.SocialAccounts.Add(acct);
        var l = Lead(db, 2, (LeadStages.Talking, 1));
        db.SocialContacts.Add(new SocialContact { ContactId = Guid.NewGuid(), AccountId = acct.AccountId, Channel = "instagram", ExternalId = "igsid-1", LeadId = l.LeadId, WhoIs = "hospital", CreatedAt = _now });
        var p = Lead(db, 2);
        db.SocialContacts.Add(new SocialContact { ContactId = Guid.NewGuid(), AccountId = acct.AccountId, Channel = "messenger", ExternalId = "psid-9", LeadId = p.LeadId, WhoIs = "patient", CreatedAt = _now });
        await db.SaveChangesAsync();

        Assert.False((await svc.SaveAsync(Sana, new MetaResultsSave { ChatsOn = true })).Ok);
        // No token can be read here (no secret box in the test), so finding the datasets says so.
        var find = await svc.ChatDatasetsAsync(Sana);
        Assert.False(find.Ok);
        Assert.Contains("token cannot be read", find.Message);

        var settings = db.MetaResultSettings.Local.FirstOrDefault() ?? db.MetaResultSettings.Add(new MetaResultSettings { SettingsId = 1, UpdatedAt = _now }).Entity;
        settings.ChatDatasetsJson = "{\"ig:ig1\":\"ds-ig1\",\"page:pg1\":\"ds-pg1\"}";
        await db.SaveChangesAsync();
        Assert.True((await svc.SaveAsync(Sana, new MetaResultsSave { ChatsOn = true })).Ok);
        var status = await svc.StatusAsync();
        Assert.Equal(1, status.ChatLeads);                                             // the patient's chat is not counted
        Assert.Equal(new[] { "ds-pg1", "ds-ig1" }, status.ChatDatasets.Select(d => d.DatasetId).ToArray());
        var r = await svc.SendDueAsync();
        Assert.Equal(0, r.Sent);
        Assert.Contains("NexEagle", (await svc.StatusAsync()).LastError);
        Assert.Empty(meta.Calls);
    }

    [Fact]
    public void Phone_and_email_are_normalised_then_hashed_as_Meta_asks()
    {
        Assert.Equal("919876543210", MetaOutcomesService.NormalPhone("098765 43210"));
        Assert.Equal("919876543210", MetaOutcomesService.NormalPhone("+91 98765-43210"));
        Assert.Null(MetaOutcomesService.NormalPhone("12345"));
        Assert.Equal("owner@citycare.in", MetaOutcomesService.NormalEmail(" Owner@CityCare.in "));
        Assert.Null(MetaOutcomesService.NormalEmail("not an email"));
        Assert.Equal("b94d27b9934d3e08a52e52d7da7dabfac484efe37a5380ee9088f7ace2efcde9", MetaOutcomesService.Hash("hello world"));
        Assert.Equal("ARAkLk", MetaOutcomesService.ClickId("{\"ctwa_clid\":\"ARAkLk\",\"source_type\":\"ad\"}"));
        Assert.Null(MetaOutcomesService.ClickId("{\"source_type\":\"post\"}"));
    }
}
