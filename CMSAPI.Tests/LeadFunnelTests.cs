#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using CMSAPI.Application.Services;
using CMSAPI.Data;
using CMSAPI.Data.Marketing;
using CMSAPI.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Xunit;

// Marketing → Leads (script 68): the lead funnel for hospitals and doctors. Stages and old names, channels, who is
// writing, moves with their history, touches from every channel, first and last touch, the automatic moves (a reply,
// a link, the first patient, a payment) and Gone quiet.
public class LeadFunnelTests
{
    private DateTime _now = new(2027, 1, 10, 6, 0, 0, DateTimeKind.Utc);
    private static readonly LeadActor Sana = new() { Name = "Sana", CanEdit = true };

    private (CmsDbContext Db, AppDbContext Product, LeadFunnelService Svc) World()
    {
        var db = new CmsDbContext(new DbContextOptionsBuilder<CmsDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var product = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        return (db, product, new LeadFunnelService(db, product, null, () => _now));
    }

    private CmsSalesLead Lead(CmsDbContext db, string stage = LeadStages.Enquiry, string? mobile = "+919800000001", int daysAgo = 3)
    {
        var l = new CmsSalesLead
        {
            LeadId = Guid.NewGuid(), HospitalName = "Seemanchal Hospital", Mobile = mobile, Source = "WhatsApp", Stage = stage, Priority = "Medium",
            CreatedAt = _now.AddDays(-daysAgo), UpdatedAt = _now.AddDays(-daysAgo), StageAt = _now.AddDays(-daysAgo),
        };
        db.CmsSalesLeads.Add(l);
        db.SaveChanges();
        return l;
    }

    private WaContact Chat(CmsDbContext db, Guid? leadId, string phone = "919800000001")
    {
        var c = new WaContact { ContactId = Guid.NewGuid(), Phone = phone, Name = "Shamim", Source = "Inbound", LeadId = leadId, Stage = "Talking", LastInboundAt = _now.AddHours(-1), CreatedAt = _now.AddDays(-3), UpdatedAt = _now };
        db.WaContacts.Add(c);
        db.SaveChanges();
        return c;
    }

    private void Wa(CmsDbContext db, WaContact c, string dir, string body, int minutesAgo, bool auto = false, Guid? broadcast = null, string? referral = null) =>
        db.WaMessages.Add(new WaMessage
        {
            MessageId = Guid.NewGuid(), ContactId = c.ContactId, Direction = dir, Body = body, IsAuto = auto, BroadcastId = broadcast, ReferralJson = referral,
            Status = dir == "In" ? "received" : "sent", CreatedAt = _now.AddMinutes(-minutesAgo),
        });

    [Fact]
    public void Old_stage_names_read_as_the_new_ones_and_moves_by_themselves_only_go_forward()
    {
        Assert.Equal(LeadStages.Enquiry, LeadStages.Normalize("New"));
        Assert.Equal(LeadStages.DemoBooked, LeadStages.Normalize("Demo Scheduled"));
        Assert.Equal(LeadStages.DemoDone, LeadStages.Normalize("Negotiation"));
        Assert.Equal(LeadStages.Onboarding, LeadStages.Normalize("Closed Won"));
        Assert.Equal(LeadStages.Lost, LeadStages.Normalize("closed lost"));
        Assert.Null(LeadStages.Normalize("Maybe"));
        Assert.True(LeadStages.Reached("Paying", LeadStages.Live));
        Assert.False(LeadStages.Reached("Lost", LeadStages.Enquiry));
        Assert.True(LeadStages.IsForward(LeadStages.Enquiry, LeadStages.Talking));
        Assert.False(LeadStages.IsForward(LeadStages.Live, LeadStages.Talking));
        Assert.False(LeadStages.IsForward(LeadStages.Lost, LeadStages.Talking));
        Assert.True(DriveRules.IsDemo(LeadStages.DemoBooked));
        Assert.False(DriveRules.IsLive(LeadStages.Onboarding));
        Assert.True(DriveRules.IsLive(LeadStages.Paying));
    }

    [Fact]
    public void Who_is_writing_and_where_a_website_lead_came_from()
    {
        Assert.Equal("hospital", LeadRules.SuggestWho(new[] { "1HMS ka price kya hai? 40 bed hospital hai Kishanganj mein" }));
        Assert.Equal("hospital", LeadRules.SuggestWho(new[] { "JOIN DD-WA-14" }));
        Assert.Equal("patient", LeadRules.SuggestWho(new[] { "Dr sahab kal OPD mein hain? pet mein dard hai" }));
        Assert.Null(LeadRules.SuggestWho(new[] { "Hello, details bhejiye" }));
        Assert.Equal("website.ads", LeadRules.WebsiteChannel(null, null, null, hasGoogleClick: true));
        Assert.Equal("website.ads", LeadRules.WebsiteChannel("google", "cpc", null));
        Assert.Equal("website.ai", LeadRules.WebsiteChannel(null, null, "https://chatgpt.com/"));
        Assert.Equal("website.search", LeadRules.WebsiteChannel(null, null, "https://www.google.com/"));
        Assert.Equal("website.social", LeadRules.WebsiteChannel("instagram", "social", null));
        Assert.Equal("website.direct", LeadRules.WebsiteChannel(null, null, null));
        Assert.Equal("whatsapp.drive", LeadRules.ChannelFromLead("WhatsApp", "instagram", "social", DriveRules.Campaign));
        Assert.Equal("9800000001", LeadRules.PhoneKey("+91 98000 00001"));
    }

    [Fact]
    public async Task Marking_a_chat_hospital_makes_a_lead_and_marking_it_patient_after_puts_it_in_Lost()
    {
        var (db, _, svc) = World();
        var c = Chat(db, null);
        Assert.False((await svc.WhoAsync(new LeadActor { Name = "Viewer" }, new LeadWhoRequest { Channel = "whatsapp", ContactId = c.ContactId, Who = "hospital" })).Ok);
        var r = await svc.WhoAsync(Sana, new LeadWhoRequest { Channel = "whatsapp", ContactId = c.ContactId, Who = "hospital" });
        Assert.True(r.Ok, r.Message);
        Assert.True(r.Data!.LeadCreated);
        var lead = await db.CmsSalesLeads.SingleAsync();
        Assert.Equal(LeadStages.Enquiry, lead.Stage);
        Assert.Equal("+919800000001", lead.Mobile);
        Assert.Equal(lead.LeadId, (await db.WaContacts.SingleAsync()).LeadId);
        Assert.Equal("who-is", (await db.LeadStageEvents.SingleAsync()).Rule);

        r = await svc.WhoAsync(Sana, new LeadWhoRequest { Channel = "whatsapp", ContactId = c.ContactId, Who = "patient" });
        Assert.True(r.Ok, r.Message);
        lead = await db.CmsSalesLeads.SingleAsync();
        Assert.Equal(LeadStages.Lost, lead.Stage);
        Assert.StartsWith("Not a fit", lead.LostReason);
        Assert.Equal("patient", (await db.WaContacts.SingleAsync()).WhoIs);
    }

    [Fact]
    public async Task A_second_chat_from_the_same_number_joins_its_lead()
    {
        var (db, _, svc) = World();
        var lead = Lead(db, mobile: "+91 98000 00001");
        var c = Chat(db, null);
        var r = await svc.WhoAsync(Sana, new LeadWhoRequest { Channel = "whatsapp", ContactId = c.ContactId, Who = "hospital" });
        Assert.False(r.Data!.LeadCreated);
        Assert.Equal(lead.LeadId, r.Data.LeadId);
        Assert.Single(await db.CmsSalesLeads.ToListAsync());
    }

    [Fact]
    public async Task Lost_needs_a_reason_going_back_needs_a_note_and_a_demo_time_books_the_demo()
    {
        var (db, _, svc) = World();
        var lead = Lead(db, LeadStages.Talking);
        Assert.False((await svc.MoveAsync(Sana, lead.LeadId, new LeadMoveRequest { Stage = "Lost" })).Ok);
        Assert.False((await svc.MoveAsync(Sana, lead.LeadId, new LeadMoveRequest { Stage = "Enquiry" })).Ok);
        Assert.False((await svc.MoveAsync(Sana, lead.LeadId, new LeadMoveRequest { Stage = "Maybe" })).Ok);

        var next = await svc.SetNextAsync(Sana, lead.LeadId, new LeadNextRequest { NextStep = "Demo with the owner", DemoAt = _now.AddDays(2), Kind = "hospital", Products = new() { "1hms" } });
        Assert.True(next.Ok, next.Message);
        Assert.Equal(LeadStages.DemoBooked, next.Data!.Stage);
        Assert.Equal(new[] { "1HMS" }, next.Data.Products);
        Assert.Equal("demo-set", (await db.LeadStageEvents.SingleAsync()).Rule);
        var both = await svc.SetNextAsync(Sana, lead.LeadId, new LeadNextRequest { Products = new() { "nexmarket", "1HMS" } });
        Assert.Equal(new[] { "1HMS", "NexMarket" }, both.Data!.Products);

        var lost = await svc.MoveAsync(Sana, lead.LeadId, new LeadMoveRequest { Stage = "Lost", Reason = "price", Note = "Wants under ₹8,000" });
        Assert.True(lost.Ok, lost.Message);
        Assert.Equal("Price: Wants under ₹8,000", lost.Data!.LostReason);
        var back = await svc.MoveAsync(Sana, lead.LeadId, new LeadMoveRequest { Stage = "Talking", Note = "They came back after the new year" });
        Assert.True(back.Ok, back.Message);
        Assert.Null(back.Data!.LostReason);
        Assert.Equal(3, await db.LeadStageEvents.CountAsync());
        Assert.Contains(back.Data.Timeline, t => t.Kind == "stage" && t.Title == "Moved to Lost");
    }

    [Fact]
    public async Task Touches_come_from_every_channel_and_a_reply_to_the_team_moves_the_lead_to_Talking()
    {
        var (db, _, svc) = World();
        var lead = Lead(db);
        var c = Chat(db, lead.LeadId);
        Wa(db, c, "In", "1HMS ka price kya hai?", 300, referral: JsonSerializer.Serialize(new { source_type = "ad", source_id = "123", headline = "One system for your hospital", ctwa_clid = "abc" }));
        Wa(db, c, "Out", "Welcome to NexEagle", 299, auto: true);
        await db.SaveChangesAsync();

        var r = await svc.WorkAsync();
        Assert.Equal(3, r.Touches);                                                   // the lead itself and two messages
        lead = await db.CmsSalesLeads.SingleAsync();
        Assert.Equal(LeadStages.Enquiry, lead.Stage);                                 // an auto-reply is not the team talking
        Assert.Equal("whatsapp.ad", lead.FirstTouchChannel);
        Assert.Contains("One system for your hospital", lead.FirstTouchDetail);
        Assert.Equal("whatsapp.ad", lead.LastTouchChannel);

        Wa(db, c, "Out", "Can we call you today?", 200);
        Wa(db, c, "In", "Haan, 5 baje call kijiye", 100);
        await db.SaveChangesAsync();
        r = await svc.WorkAsync();
        Assert.Equal(2, r.Touches);
        Assert.Equal(1, r.Moved);
        lead = await db.CmsSalesLeads.SingleAsync();
        Assert.Equal(LeadStages.Talking, lead.Stage);
        var ev = await db.LeadStageEvents.Where(e => e.ToStage == LeadStages.Talking).SingleAsync();
        Assert.Equal("replied", ev.Rule);
        Assert.Equal(0, (await svc.WorkAsync()).Touches);                           // each message is read once

        var detail = (await svc.GetAsync(lead.LeadId)).Data!;
        Assert.Equal("WhatsApp in · from a click-to-WhatsApp ad", detail.Timeline.Last(t => t.Kind == "in").Title);
        Assert.Contains($"whatsapp:{c.ContactId}", detail.Chats);
    }

    [Fact]
    public async Task A_reply_within_a_week_of_a_broadcast_is_a_broadcast_reply_and_a_form_is_the_last_touch()
    {
        var (db, _, svc) = World();
        var lead = Lead(db, daysAgo: 20);
        var c = Chat(db, lead.LeadId);
        var b = Guid.NewGuid();
        Wa(db, c, "Out", "New year offer", 3 * 24 * 60, broadcast: b);
        Wa(db, c, "In", "Details bhejiye", 2 * 24 * 60);
        db.GoogleLeads.Add(new GoogleLead { GoogleLeadId = Guid.NewGuid(), AccountId = Guid.NewGuid(), LeadId = lead.LeadId, Source = "web", FormName = "Book a demo", UtmSource = "google", UtmMedium = "cpc", ReceivedAt = _now.AddHours(-5) });
        await db.SaveChangesAsync();
        await svc.WorkAsync();
        var touches = await db.LeadTouches.ToListAsync();
        Assert.Contains(touches, t => t.Kind == "in" && t.Channel == "whatsapp.broadcast");
        Assert.Contains(touches, t => t.Kind == "form" && t.Channel == "website.ads");
        lead = await db.CmsSalesLeads.SingleAsync();
        Assert.Equal("whatsapp.broadcast", lead.FirstTouchChannel);
        Assert.Equal("website.ads", lead.LastTouchChannel);
        Assert.Equal(LeadStages.Talking, lead.Stage);                                // they replied to the broadcast
    }

    [Fact]
    public async Task The_product_database_moves_leads_to_Onboarding_Live_and_Paying()
    {
        var (db, product, svc) = World();
        var byPhone = Lead(db, LeadStages.DemoDone, "+91 98000 00002");
        var linked = Lead(db, LeadStages.Talking, null);
        var paying = Lead(db, LeadStages.Onboarding, null);
        var h1 = Guid.NewGuid(); var h2 = Guid.NewGuid(); var h3 = Guid.NewGuid();
        product.Hospitals.AddRange(
            new Hospital { HospitalID = h1, Name = "Noor Hospital", Contact = "9800000002" },
            new Hospital { HospitalID = h2, Name = "City Care", Contact = "9800000099" },
            new Hospital { HospitalID = h3, Name = "Al-Shifa", Contact = "9800000098" });
        product.PatientRegistrations.Add(new PatientRegistration { RegistrationId = Guid.NewGuid(), HospitalID = h2, PatientID = "P1", FullName = "Test", RegisteredAt = _now.AddDays(-1) });
        product.HospitalSubscriptionPayments.Add(new HospitalSubscriptionPayment { PaymentId = Guid.NewGuid(), HospitalId = h3, HospitalSubscriptionId = Guid.NewGuid(), Amount = 12000, Status = "Approved" });
        await product.SaveChangesAsync();

        var link = await svc.LinkAsync(Sana, linked.LeadId, new LeadLinkRequest { HospitalId = h2 });
        Assert.True(link.Ok, link.Message);
        Assert.Equal(LeadStages.Onboarding, link.Data!.Stage);
        Assert.Equal("City Care", link.Data.HospitalName);
        Assert.False((await svc.LinkAsync(Sana, paying.LeadId, new LeadLinkRequest { HospitalId = h2 })).Ok);   // already another lead's
        Assert.False((await svc.LinkAsync(Sana, paying.LeadId, new LeadLinkRequest { HospitalId = Guid.NewGuid() })).Ok);
        paying.HospitalId = h3;
        await db.SaveChangesAsync();

        await svc.WorkAsync();
        var leads = await db.CmsSalesLeads.ToDictionaryAsync(l => l.LeadId);
        Assert.Equal(h1, leads[byPhone.LeadId].HospitalId);
        Assert.Equal(LeadStages.Onboarding, leads[byPhone.LeadId].Stage);           // matched by phone, no patient yet
        Assert.Equal(LeadStages.Live, leads[linked.LeadId].Stage);                  // City Care registered a patient
        Assert.Equal(LeadStages.Paying, leads[paying.LeadId].Stage);                // Al-Shifa's payment was approved
        Assert.Contains(await db.LeadStageEvents.ToListAsync(), e => e.Rule == "first-patient");
        Assert.Contains(await db.LeadStageEvents.ToListAsync(), e => e.Rule == "paid");
    }

    private sealed class FakeRad : IRadHospitalsService, IRadSubscriptionsService
    {
        public List<RadHospitalItem> Centres { get; } = new();
        public List<RadPaymentRequestItem>? Payments { get; set; } = new();
        public Task<List<RadHospitalItem>> GetAllAsync() => Task.FromResult(Centres.ToList());
        public Task<List<RadPaymentRequestItem>?> GetPaymentRequestsAsync() => Task.FromResult(Payments);
        public Task<RadReviewResult> ApproveAsync(Guid requestId, string? reviewNote) => throw new NotSupportedException();
        public Task<RadReviewResult> RejectAsync(Guid requestId, string reason) => throw new NotSupportedException();
    }

    [Fact]
    public async Task One_Rad_centres_are_linked_by_a_staff_mobile_and_move_to_Live_and_Paying()
    {
        var db = new CmsDbContext(new DbContextOptionsBuilder<CmsDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var rad = new FakeRad();
        var svc = new LeadFunnelService(db, null, null, () => _now, rad, rad);
        var trial = Lead(db, LeadStages.DemoDone, "+91 98000 00021");
        var paid = Lead(db, LeadStages.Talking, null);
        var plan = Lead(db, LeadStages.Talking, null);
        Guid c1 = Guid.NewGuid(), c2 = Guid.NewGuid(), c3 = Guid.NewGuid();
        rad.Centres.Add(new RadHospitalItem { HospitalId = c1, HospitalName = "Purnia Scan Centre", Status = "Active", SubscriptionStatus = "Trial", Staff = { new RadStaffItem { FullName = "Owner", Mobile = "9800000021" } } });
        rad.Centres.Add(new RadHospitalItem { HospitalId = c2, HospitalName = "Kishanganj Diagnostics", Status = "Active", SubscriptionStatus = "Trial" });
        rad.Centres.Add(new RadHospitalItem { HospitalId = c3, HospitalName = "Katihar Imaging", Status = "Active", SubscriptionStatus = "Active" });
        rad.Payments!.Add(new RadPaymentRequestItem { RequestId = Guid.NewGuid(), HospitalId = c2, Status = "Approved", Amount = 25000 });

        Assert.False((await svc.LinkAsync(Sana, paid.LeadId, new LeadLinkRequest { RadCentreId = Guid.NewGuid() })).Ok);
        var link = await svc.LinkAsync(Sana, paid.LeadId, new LeadLinkRequest { RadCentreId = c2 });
        Assert.True(link.Ok, link.Message);
        Assert.Equal(LeadStages.Onboarding, link.Data!.Stage);
        Assert.Equal("Kishanganj Diagnostics", link.Data.RadCentreName);
        Assert.True((await svc.LinkAsync(Sana, plan.LeadId, new LeadLinkRequest { RadCentreId = c3 })).Ok);

        await svc.WorkAsync();
        var leads = await db.CmsSalesLeads.ToDictionaryAsync(l => l.LeadId);
        Assert.Equal(c1, leads[trial.LeadId].RadCentreId);                          // matched by the owner's mobile
        Assert.Equal("diagnostic", leads[trial.LeadId].Kind);
        Assert.Equal(LeadStages.Live, leads[trial.LeadId].Stage);                   // on trial on 1Rad
        Assert.Equal(LeadStages.Paying, leads[paid.LeadId].Stage);                  // its payment was approved
        Assert.Equal(LeadStages.Paying, leads[plan.LeadId].Stage);                  // on a paid plan
        Assert.Contains(await db.LeadStageEvents.ToListAsync(), e => e.Rule == "rad-live");

        rad.Centres.Clear();                                                         // 1Rad not reachable: nothing changes
        Assert.Equal(503, (await svc.LinkAsync(Sana, trial.LeadId, new LeadLinkRequest { RadCentreId = c1 })).Status);
    }

    [Fact]
    public async Task A_stage_changed_in_Sales_leads_is_kept_in_the_history_with_its_new_name()
    {
        var (db, _, svc) = World();
        var lead = Lead(db, LeadStages.Talking);
        await svc.WorkAsync();                                                       // the first stage it had
        lead.Stage = "Closed Won";
        lead.UpdatedAt = _now;
        await db.SaveChangesAsync();
        await svc.WorkAsync();
        lead = await db.CmsSalesLeads.SingleAsync();
        Assert.Equal(LeadStages.Onboarding, lead.Stage);
        var ev = await db.LeadStageEvents.OrderByDescending(e => e.At).FirstAsync();
        Assert.Equal(LeadStages.Talking, ev.FromStage);
        Assert.Equal(LeadStages.Onboarding, ev.ToStage);
        Assert.Equal("edited", ev.Rule);
    }

    [Fact]
    public async Task Leads_with_no_contact_for_two_weeks_go_quiet_until_the_next_message()
    {
        var (db, _, svc) = World();
        var quiet = Lead(db, daysAgo: 20);
        var fresh = Lead(db, daysAgo: 2, mobile: "+919800000003");
        var r = await svc.WorkAsync();
        Assert.Equal(1, r.GoneQuiet);
        Assert.NotNull((await db.CmsSalesLeads.FindAsync(quiet.LeadId))!.GoneQuietAt);
        Assert.Null((await db.CmsSalesLeads.FindAsync(fresh.LeadId))!.GoneQuietAt);

        var c = Chat(db, quiet.LeadId);
        Wa(db, c, "In", "Sorry, was travelling", 10);
        await db.SaveChangesAsync();
        await svc.WorkAsync();
        Assert.Null((await db.CmsSalesLeads.FindAsync(quiet.LeadId))!.GoneQuietAt);
    }

    [Fact]
    public async Task New_chats_get_a_guess_at_who_is_writing()
    {
        var (db, _, svc) = World();
        var h = Chat(db, null, "919800000011");
        var p = Chat(db, null, "919800000012");
        Wa(db, h, "In", "Hamare clinic ke liye software chahiye", 30);
        Wa(db, p, "In", "Doctor sahab ka appointment chahiye", 30);
        await db.SaveChangesAsync();
        var r = await svc.WorkAsync();
        Assert.Equal(2, r.Suggested);
        Assert.Equal("hospital", (await db.WaContacts.FindAsync(h.ContactId))!.WhoIsSuggested);
        Assert.Equal("patient", (await db.WaContacts.FindAsync(p.ContactId))!.WhoIsSuggested);
        Assert.Null((await db.WaContacts.FindAsync(h.ContactId))!.LeadId);           // a guess makes no lead
    }

    [Fact]
    public void A_referral_reads_as_the_ad_it_came_from()
    {
        Assert.Equal("Ad: One system (ad 42)", LeadFunnelService.Referral("{\"source_type\":\"ad\",\"source_id\":\"42\",\"headline\":\"One system\"}"));
        Assert.Equal("Post (post 7)", LeadFunnelService.Referral("{\"source_type\":\"post\",\"source_id\":\"7\"}"));
        Assert.Null(LeadFunnelService.Referral(null));
    }
}
