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

// What hospitals and doctors ask (MARKETING-35): questions and objections in leads' messages sorted into topics, cleaned
// of names, phones, emails and links, counted against the period before.
public class LeadAskedTests
{
    private readonly DateTime _now = new(2027, 1, 4, 4, 30, 0, DateTimeKind.Utc);   // Monday 10:00 India time

    [Theory]
    [InlineData("1HMS ka price kitna hai per year?", "price")]
    [InlineData("Is it ABDM compliant? ABHA id bana sakte hain?", "abdm")]
    [InlineData("Hamara purana data excel me hai, kya import hoga?", "migration")]
    [InlineData("Staff ko training kaun dega?", "training")]
    [InlineData("Internet nahi ho to offline chalega kya", "hardware")]
    [InlineData("क्या यह हिंदी में है?", "language")]
    [InlineData("Can you come for a demo on Saturday?", "demo")]
    [InlineData("Does it have pharmacy and billing with GST?", "features")]
    [InlineData("Login nahi ho raha, password problem", "support")]
    [InlineData("Is our patient data safe? Where is the backup?", "security")]
    [InlineData("We are already using another software", "switching")]
    [InlineData("Free trial milega kya?", "trial")]
    [InlineData("Abhi nahi, next month baat karte hain", "timing")]
    [InlineData("How do I get verified on Doctor Dekho?", "listing")]
    [InlineData("Marketing ke liye kuch hai? Zyada patients kaise aayenge?", "marketing")]
    [InlineData("Does NexMarket track leads from Facebook?", "marketing")]
    [InlineData("Who made this app?", "other")]
    public void Each_topic_is_recognised(string text, string topic) => Assert.Contains(topic, LeadAskedRules.Classify(text));

    [Theory]
    [InlineData("Hi")]
    [InlineData("ok thanks 🙏")]
    [InlineData("JOIN")]
    [InlineData("I am Dr Alam from City Care Hospital")]   // not a question
    [InlineData("")]
    public void Greetings_and_statements_are_not_questions(string text) => Assert.Empty(LeadAskedRules.Classify(text));

    [Fact]
    public void One_message_can_be_about_several_topics() =>
        Assert.Equal(new[] { "price", "abdm" }, LeadAskedRules.Classify("Price kya hai aur ABDM ready hai?").ToArray());

    [Fact]
    public void Names_phones_emails_and_links_are_taken_out()
    {
        var q = LeadAskedRules.Clean("Hi, Dr Shamim Alam here from Shifa Hospital. Price for 1HMS? Call +91 98765 43210 or shamim@shifa.in, see https://shifa.in/about",
            "Shifa Hospital", "Dr Shamim Alam");
        Assert.DoesNotContain("Shamim", q);
        Assert.DoesNotContain("Alam", q);
        Assert.DoesNotContain("Shifa", q);
        Assert.DoesNotContain("98765", q);
        Assert.DoesNotContain("@", q);
        Assert.DoesNotContain("http", q);
        Assert.Contains("Price for 1HMS?", q);
        Assert.Contains("Hospital", q);                     // common words stay, so the sentence still reads
    }

    private CmsDbContext Db() => new(new DbContextOptionsBuilder<CmsDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private (CmsSalesLead Lead, WaContact Contact) Lead(CmsDbContext db, string name, string stage = "Talking")
    {
        var l = new CmsSalesLead { LeadId = Guid.NewGuid(), HospitalName = name, ContactName = "Dr Rehan", Source = "WhatsApp", Stage = stage, Priority = "Medium", CreatedAt = _now.AddDays(-30), UpdatedAt = _now.AddDays(-30) };
        var c = new WaContact { ContactId = Guid.NewGuid(), Phone = "91980000" + Random.Shared.Next(1000, 9999), Source = "Inbound", WhoIs = "hospital", LeadId = l.LeadId, CreatedAt = _now.AddDays(-30), UpdatedAt = _now.AddDays(-30) };
        db.CmsSalesLeads.Add(l);
        db.WaContacts.Add(c);
        return (l, c);
    }

    private void Msg(CmsDbContext db, WaContact c, string body, int daysAgo, string dir = "In") =>
        db.WaMessages.Add(new WaMessage { MessageId = Guid.NewGuid(), ContactId = c.ContactId, Direction = dir, Body = body, Status = "received", CreatedAt = _now.AddDays(-daysAgo) });

    [Fact]
    public async Task The_run_sorts_leads_messages_once_and_the_page_counts_them_against_the_week_before()
    {
        var db = Db();
        var (a, ca) = Lead(db, "Rehan Nursing Home");
        var (b, cb) = Lead(db, "Noor Clinic", "Lost");
        Msg(db, ca, "1HMS ka price kitna hai? Rehan Nursing Home ke liye", 2);
        Msg(db, ca, "ok thanks", 2);
        Msg(db, ca, "Our price is ₹12,000 a year", 2, "Out");          // the team's message is not a question from them
        Msg(db, cb, "Bahut mehenga hai, budget nahi hai", 3);
        Msg(db, cb, "Is it ABDM ready?", 10);                           // the week before
        Msg(db, cb, "ABDM ka kya status hai?", 9);
        var patient = new WaContact { ContactId = Guid.NewGuid(), Phone = "919811112222", Source = "Inbound", WhoIs = "patient", CreatedAt = _now, UpdatedAt = _now };
        db.WaContacts.Add(patient);
        Msg(db, patient, "Doctor ki fees kitni hai?", 1);                // patients are not leads
        await db.SaveChangesAsync();

        var funnel = new LeadFunnelService(db, null, null, () => _now);
        var r = await funnel.WorkAsync();
        Assert.Equal(4, r.Asked);
        Assert.Equal(0, (await funnel.WorkAsync()).Asked);              // once each
        var stored = await db.LeadAsked.ToListAsync();
        Assert.All(stored, x => Assert.DoesNotContain("Rehan", x.Question));

        var reports = new LeadReportsService(db, null, null, null, null, () => _now);
        var week = await reports.AskedAsync(new LeadAskedQuery());
        Assert.Equal(new DateOnly(2026, 12, 29), week.From);
        Assert.Equal(2, week.Messages);
        Assert.Equal(2, week.Leads);
        var price = week.Topics.First();
        Assert.Equal("price", price.Topic);
        Assert.Equal(2, price.Count);
        Assert.Equal(1, price.LostAfter);
        Assert.Equal(2, price.ByArea["whatsapp"]);
        Assert.Equal(2, price.Examples.Count);
        var abdm = week.Topics.Single(t => t.Topic == "abdm");
        Assert.Equal(0, abdm.Count);
        Assert.Equal(2, abdm.Previous);

        var only = await reports.AskedAsync(new LeadAskedQuery { Topic = "price", Channel = "instagram" });
        Assert.Empty(only.Topics);
    }
}
