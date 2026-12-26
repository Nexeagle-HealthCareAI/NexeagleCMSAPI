#nullable enable
using System;
using System.Linq;
using System.Threading.Tasks;
using CMSAPI.Application.Models;
using CMSAPI.Application.Services;
using CMSAPI.Data;
using CMSAPI.Data.Marketing;
using CMSAPI.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Xunit;

// Marketing → Leads (MARKETING-34): the funnel for a period, where lost leads stopped, days between stages, channels and
// what paid ones cost, the board, Today, and logging a call or a demo's outcome from the lead's page.
public class LeadReportsTests
{
    private readonly DateTime _now = new(2027, 2, 1, 6, 30, 0, DateTimeKind.Utc);     // 12:00 India time
    private static readonly LeadActor Sana = new() { Name = "Sana", CanEdit = true };

    private (CmsDbContext Db, LeadReportsService Reports, LeadFunnelService Funnel) World()
    {
        var db = new CmsDbContext(new DbContextOptionsBuilder<CmsDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        return (db, new LeadReportsService(db, null, null, null, null, () => _now), new LeadFunnelService(db, null, null, () => _now));
    }

    private CmsSalesLead Lead(CmsDbContext db, string channel, int daysAgo, params (string Stage, int DaysAgo)[] path)
    {
        var start = _now.AddDays(-daysAgo);
        var l = new CmsSalesLead
        {
            LeadId = Guid.NewGuid(), HospitalName = $"Lead {Guid.NewGuid():N}"[..12], Source = "WhatsApp", Stage = LeadStages.Enquiry, Priority = "Medium",
            FirstTouchChannel = channel, FirstTouchAt = start, LastTouchChannel = channel, CreatedAt = start, UpdatedAt = start, StageAt = start,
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
        db.SaveChanges();
        return l;
    }

    [Fact]
    public async Task The_funnel_counts_every_stage_a_lead_passed_and_where_lost_leads_stopped()
    {
        var (db, reports, _) = World();
        Lead(db, "whatsapp.ad", 30);
        Lead(db, "whatsapp.ad", 30, (LeadStages.Talking, 28));
        Lead(db, "whatsapp.ad", 30, (LeadStages.Talking, 29), (LeadStages.DemoBooked, 25), (LeadStages.DemoDone, 24));
        var paid = Lead(db, "website.ads", 40, (LeadStages.Talking, 39), (LeadStages.DemoBooked, 35), (LeadStages.Onboarding, 30), (LeadStages.Live, 20), (LeadStages.Paying, 10));
        paid.DealValue = 12000;
        var lost = Lead(db, "facebook.form", 20, (LeadStages.Talking, 19), (LeadStages.Lost, 15));
        lost.LostReason = "Price: wants less";
        Lead(db, "whatsapp.ad", 120);                                             // in the 90 days before
        await db.SaveChangesAsync();

        var f = await reports.FunnelAsync(new LeadQuery(), null);
        Assert.Equal(5, f.Enquiries);
        Assert.Equal(new[] { 5, 4, 2, 2, 1, 1, 1 }, f.Stages.Select(s => s.Reached).ToArray());   // Demo done counts the one that skipped it
        Assert.Equal(80, f.Stages[1].MovedOnPct);
        Assert.Equal(LeadStages.DemoBooked, f.BiggestDrop);                            // 4 → 2
        Assert.Equal(12000, f.PayingValue);
        var lostRow = Assert.Single(f.Lost);
        Assert.Equal(LeadStages.Talking, lostRow.StageLeft);
        Assert.Equal("Price", lostRow.TopReason);
        Assert.Equal(5, f.MedianEnquiryToDemoDays);                                   // both booked 5 days in
        Assert.Equal(1, f.PreviousEnquiries);

        var ads = await reports.FunnelAsync(new LeadQuery { Channel = "whatsapp" }, null);
        Assert.Equal(3, ads.Enquiries);
    }

    [Fact]
    public async Task Channels_show_what_each_brought_and_what_Meta_ads_and_broadcasts_cost()
    {
        var (db, reports, _) = World();
        Lead(db, "whatsapp.ad", 10, (LeadStages.Talking, 9), (LeadStages.DemoBooked, 8));
        Lead(db, "whatsapp.ad", 10);
        Lead(db, "facebook.form", 10);
        Lead(db, "whatsapp.broadcast", 5, (LeadStages.Talking, 4), (LeadStages.DemoBooked, 3));
        var acct = Guid.NewGuid(); var dd = Guid.NewGuid();
        db.SocialAccounts.AddRange(new SocialAccount { AccountId = acct, Name = "NexEagle", AdAccountId = "act_1" }, new SocialAccount { AccountId = dd, Name = "Doctor Dekho", AdAccountId = "act_2" });
        var day = DateTime.SpecifyKind(_now.Date.AddDays(-5), DateTimeKind.Unspecified);
        db.SocialAdStats.AddRange(
            new SocialAdStat { AccountId = acct, Day = day, Level = "campaign", ObjectId = "c1", Name = "1HMS CTWA", Spend = 3000, Conversations = 30, Leads = 0 },
            new SocialAdStat { AccountId = acct, Day = day, Level = "campaign", ObjectId = "c2", Name = "1HMS form", Spend = 1000, Conversations = 0, Leads = 10 },
            new SocialAdStat { AccountId = dd, Day = day, Level = "campaign", ObjectId = "c3", Name = "Patients", Spend = 9999, Conversations = 50, Leads = 0 });
        var hosp = new WaContact { ContactId = Guid.NewGuid(), Phone = "919800000001", Source = "Inbound", WhoIs = "hospital", CreatedAt = _now, UpdatedAt = _now };
        var patient = new WaContact { ContactId = Guid.NewGuid(), Phone = "919800000002", Source = "Inbound", WhoIs = "patient", CreatedAt = _now, UpdatedAt = _now };
        db.WaContacts.AddRange(hosp, patient);
        var b = Guid.NewGuid();
        db.WaMessages.AddRange(
            new WaMessage { MessageId = Guid.NewGuid(), ContactId = hosp.ContactId, Direction = "Out", BroadcastId = b, Cost = 0.86m, Status = "delivered", CreatedAt = _now.AddDays(-6) },
            new WaMessage { MessageId = Guid.NewGuid(), ContactId = patient.ContactId, Direction = "Out", BroadcastId = b, Cost = 0.86m, Status = "delivered", CreatedAt = _now.AddDays(-6) });
        await db.SaveChangesAsync();

        var c = await reports.ChannelsAsync(new LeadQuery(), null);
        var ad = c.Rows.Single(r => r.Channel == "whatsapp.ad");
        Assert.Equal(2, ad.Enquiries);
        Assert.Equal(1, ad.Demos);
        Assert.Equal(50, ad.ToDemoPct);
        Assert.Equal(4, c.Total.Enquiries);
        var ctwa = c.Paid.Single(p => p.Key == "meta-ctwa");
        Assert.Equal(3000, ctwa.Spend);                                               // Doctor Dekho's account left out
        Assert.Equal(3000, ctwa.PerDemo);
        Assert.Equal(1000, c.Paid.Single(p => p.Key == "meta-forms").Spend);
        Assert.Equal(0.86m, c.Paid.Single(p => p.Key == "wa-broadcast").Spend);      // only the message to a hospital
        Assert.Null(c.Paid.Single(p => p.Key == "google-ads").Spend);
    }

    [Fact]
    public async Task The_board_shows_who_waits_for_a_reply_and_Today_asks_about_past_demos()
    {
        var (db, reports, funnel) = World();
        var waiting = Lead(db, "whatsapp.ad", 3);
        db.LeadTouches.AddRange(
            new LeadTouch { TouchId = Guid.NewGuid(), LeadId = waiting.LeadId, Channel = "whatsapp.direct", Kind = "out", RefType = "wa", RefId = Guid.NewGuid(), At = _now.AddHours(-3) },
            new LeadTouch { TouchId = Guid.NewGuid(), LeadId = waiting.LeadId, Channel = "whatsapp.direct", Kind = "in", RefType = "wa", RefId = Guid.NewGuid(), At = _now.AddMinutes(-40) },
            new LeadTouch { TouchId = Guid.NewGuid(), LeadId = waiting.LeadId, Channel = "whatsapp.direct", Kind = "auto", RefType = "wa", RefId = Guid.NewGuid(), At = _now.AddMinutes(-39) });
        var demo = Lead(db, "website.ads", 10, (LeadStages.Talking, 8), (LeadStages.DemoBooked, 6));
        demo.DemoAt = _now.AddDays(-1);
        var soon = Lead(db, "website.ads", 10, (LeadStages.Talking, 8), (LeadStages.DemoBooked, 6));
        soon.DemoAt = _now.AddHours(20);
        var lost = Lead(db, "website.ads", 10, (LeadStages.Lost, 2));
        await db.SaveChangesAsync();

        var board = await reports.BoardAsync(new LeadBoardQuery(), null);
        Assert.Equal(7, board.Columns.Count);                                         // Lost hidden
        var card = board.Columns.Single(c => c.Stage == LeadStages.Enquiry).Cards.Single();
        Assert.Equal(_now.AddMinutes(-40), card.WaitingSince);                        // an auto-reply is not the team
        Assert.Equal(2, board.Columns.Single(c => c.Stage == LeadStages.DemoBooked).Count);
        Assert.Equal(waiting.LeadId, Assert.Single(board.Today.Waiting).LeadId);
        Assert.Equal(soon.LeadId, Assert.Single(board.Today.DemosSoon).LeadId);
        Assert.Equal(demo.LeadId, Assert.Single(board.Today.DemoCheck).LeadId);
        Assert.Equal(8, (await reports.BoardAsync(new LeadBoardQuery { ShowLost = true }, null)).Columns.Count);
        Assert.Single((await reports.BoardAsync(new LeadBoardQuery { NeedsReply = true }, null)).Columns.SelectMany(c => c.Cards));

        var done = await funnel.DemoOutcomeAsync(Sana, demo.LeadId, new LeadDemoOutcomeRequest { Outcome = "done" });
        Assert.True(done.Ok, done.Message);
        Assert.Equal(LeadStages.DemoDone, done.Data!.Stage);
        Assert.False((await funnel.DemoOutcomeAsync(Sana, soon.LeadId, new LeadDemoOutcomeRequest { Outcome = "moved", DemoAt = _now.AddHours(-1) })).Ok);
        var noShow = await funnel.DemoOutcomeAsync(Sana, soon.LeadId, new LeadDemoOutcomeRequest { Outcome = "no-show" });
        Assert.Null(noShow.Data!.DemoAt);
        Assert.Contains("no-show", noShow.Data.NextStep);
        Assert.False((await funnel.DemoOutcomeAsync(Sana, lost.LeadId, new LeadDemoOutcomeRequest { Outcome = "done" })).Ok);
    }

    [Fact]
    public async Task Logging_a_call_moves_an_enquiry_to_Talking_and_counts_as_contact()
    {
        var (db, _, funnel) = World();
        var lead = Lead(db, "whatsapp.ad", 20);
        lead.GoneQuietAt = _now.AddDays(-2);
        await db.SaveChangesAsync();
        Assert.False((await funnel.LogAsync(Sana, lead.LeadId, new LeadLogRequest { Kind = "email", Text = "x" })).Ok);
        Assert.False((await funnel.LogAsync(Sana, lead.LeadId, new LeadLogRequest { Kind = "call", Text = " " })).Ok);
        var r = await funnel.LogAsync(Sana, lead.LeadId, new LeadLogRequest { Kind = "call", Text = "Owner wants a demo next week" });
        Assert.True(r.Ok, r.Message);
        Assert.Equal(LeadStages.Talking, r.Data!.Stage);
        Assert.False(r.Data.GoneQuiet);
        Assert.Equal("Call logged", r.Data.Timeline.First(t => t.Kind == "call").Title);
        Assert.Equal(1, await db.CmsSalesLeadFollowUps.CountAsync());
        Assert.Equal(0, (await funnel.WorkAsync()).Touches - 1);                    // only the lead's own row is new; the call is not read twice
        var note = await funnel.LogAsync(Sana, lead.LeadId, new LeadLogRequest { Kind = "note", Text = "Prefers Hindi" });
        Assert.Equal("Logged.", note.Message);
    }

    [Fact]
    public async Task A_lead_gets_an_owner_and_loses_it()
    {
        var (db, _, funnel) = World();
        var lead = Lead(db, "whatsapp.ad", 2);
        var user = new CmsUser { UserId = Guid.NewGuid(), FullName = "Tasquil", Email = "t@example.com" };
        db.CmsUsers.Add(user);
        await db.SaveChangesAsync();
        Assert.False((await funnel.SetNextAsync(Sana, lead.LeadId, new LeadNextRequest { OwnerId = Guid.NewGuid() })).Ok);
        Assert.Equal("Tasquil", (await funnel.SetNextAsync(Sana, lead.LeadId, new LeadNextRequest { OwnerId = user.UserId })).Data!.Owner);
        Assert.Null((await funnel.SetNextAsync(Sana, lead.LeadId, new LeadNextRequest { ClearOwner = true })).Data!.Owner);
    }
}
