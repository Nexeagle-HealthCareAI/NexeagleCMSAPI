#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using CMSAPI.Data;
using CMSAPI.Data.WhatsApp;
using CMSAPI.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Xunit;

// The auto-replies run end to end: an incoming message becomes an enquiry, a set answer goes out once and is logged,
// a medical question waits for a person, and a person replying clears it.
public class WhatsAppAutoServiceTests
{
    private static readonly DateTime Now = new(2026, 12, 14, 6, 0, 0, DateTimeKind.Utc);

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

    private static (CmsDbContext Db, Meta Meta, WaAutoService Auto) Setup(bool on = true)
    {
        var db = new CmsDbContext(new DbContextOptionsBuilder<CmsDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        db.WaAutoRules.Add(new WaAutoRulesRow
        {
            RulesId = 1, IsOn = on, OnSince = Now.AddDays(-1), HoursText = "We are open 9 to 6.", HandoverText = "A member of the team will reply soon.",
            WelcomeText = "Welcome to NexEagle.", MaxPerDay = 3, FollowUpAfterHours = 4, UpdatedAt = Now,
        });
        var meta = new Meta();
        return (db, meta, new WaAutoService(db, meta, () => Now));
    }

    private static WaContact Writes(CmsDbContext db, string text, double minutesAgo = 1, WaContact? to = null)
    {
        var at = Now.AddMinutes(-minutesAgo);
        var c = to ?? new WaContact { ContactId = Guid.NewGuid(), Phone = "919000000001", Source = "Inbound", CreatedAt = at, UpdatedAt = at };
        if (to == null) db.WaContacts.Add(c);
        c.LastInboundAt = at;
        db.WaMessages.Add(new WaMessage { MessageId = Guid.NewGuid(), ContactId = c.ContactId, Direction = "In", Type = "text", Body = text, Status = "received", CreatedAt = at });
        return c;
    }

    [Fact]
    public async Task A_new_question_with_a_set_answer_is_answered_once_and_logged()
    {
        var (db, meta, auto) = Setup();
        var c = Writes(db, "Hi, what are your timings?");
        await db.SaveChangesAsync();

        await auto.RunAsync(CancellationToken.None);

        Assert.Single(meta.Sent);
        Assert.Equal("Welcome to NexEagle.\n\nWe are open 9 to 6.", meta.Sent[0]["text"]!["body"]!.GetValue<string>());
        var reply = db.WaMessages.Single(m => m.Direction == "Out");
        Assert.True(reply.IsAuto);
        Assert.Null(reply.SentByUserId);
        Assert.Equal("New", c.Stage);
        Assert.False(c.NeedsPerson);
        var log = Assert.Single(db.WaAutoLogs);
        Assert.Equal("Replied", log.Action);
        Assert.Equal("welcome,hours", log.Kinds);

        // Run again: nothing is answered twice.
        await auto.RunAsync(CancellationToken.None);
        Assert.Single(meta.Sent);
    }

    [Fact]
    public async Task A_medical_question_waits_for_a_person_and_a_person_replying_clears_it()
    {
        var (db, meta, auto) = Setup();
        var c = Writes(db, "pet me bahut dard hai, kya karun?");
        await db.SaveChangesAsync();

        await auto.RunAsync(CancellationToken.None);

        Assert.True(c.NeedsPerson);
        Assert.Contains("Medical", c.NeedsPersonReason);
        Assert.Equal("Welcome to NexEagle.\n\nA member of the team will reply soon.", meta.Sent.Single()["text"]!["body"]!.GetValue<string>());
        Assert.Equal("HandedOver", db.WaAutoLogs.Single().Action);

        var person = new WaActor { UserId = Guid.NewGuid(), Name = "Asha", CanReply = true };
        var counts = await auto.CountsAsync();
        Assert.Equal(1, counts.NeedsPerson);
        var handled = await auto.HandledAsync(person, c.ContactId);
        Assert.True(handled.Ok);
        Assert.False(c.NeedsPerson);
    }

    [Fact]
    public async Task When_off_nothing_is_sent_but_enquiries_are_still_kept()
    {
        var (db, meta, auto) = Setup(on: false);
        var c = Writes(db, "fees kitna hai?");
        await db.SaveChangesAsync();

        await auto.RunAsync(CancellationToken.None);

        Assert.Empty(meta.Sent);
        Assert.Equal("New", c.Stage);
        Assert.True(c.NeedsPerson);
    }

    [Fact]
    public async Task A_burst_waits_until_the_person_pauses()
    {
        var (db, meta, auto) = Setup();
        Writes(db, "timings?", minutesAgo: 0.1);
        await db.SaveChangesAsync();
        await auto.RunAsync(CancellationToken.None);
        Assert.Empty(meta.Sent);
        Assert.Empty(db.WaAutoLogs);
    }

    [Fact]
    public async Task Only_people_who_may_reply_change_stages_or_send_set_answers()
    {
        var (db, meta, auto) = Setup();
        var c = Writes(db, "hello");
        await db.SaveChangesAsync();
        var reader = new WaActor { UserId = Guid.NewGuid(), Name = "Viewer" };
        Assert.Equal(403, (await auto.SetStageAsync(reader, c.ContactId, "Converted")).Status);
        Assert.Equal(403, (await auto.SendSetAnswerAsync(reader, c.ContactId, "hours")).Status);
        Assert.Equal(403, (await auto.SaveRulesAsync(reader, new WaAutoRulesSave { IsOn = false })).Status);

        var person = new WaActor { UserId = Guid.NewGuid(), Name = "Asha", CanReply = true };
        Assert.Equal(400, (await auto.SetStageAsync(person, c.ContactId, "Won")).Status);
        Assert.Equal(409, (await auto.SendSetAnswerAsync(person, c.ContactId, "address")).Status);   // no address written
        var sent = await auto.SendSetAnswerAsync(person, c.ContactId, "hours");
        Assert.True(sent.Ok, sent.Message);
        Assert.Equal("We are open 9 to 6.", sent.Data!.Body);
        Assert.Equal("Talking", c.Stage);
        Assert.True((await auto.SetStageAsync(person, c.ContactId, "converted")).Ok);
        Assert.Equal("Converted", c.Stage);
    }
}
