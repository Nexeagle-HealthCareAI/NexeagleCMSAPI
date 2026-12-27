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

// Old leads the CMS couldn't place: Manual becomes "added by hand", and a person can say where a lead came from.
public class LeadChannelSetTests
{
    private readonly DateTime _now = new(2027, 1, 4, 6, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Manual_leads_show_as_added_by_hand_and_a_person_can_set_the_channel_which_the_run_keeps()
    {
        var db = new CmsDbContext(new DbContextOptionsBuilder<CmsDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var made = _now.AddDays(-120);
        var manual = new CmsSalesLead { LeadId = Guid.NewGuid(), HospitalName = "Kamal Hospital", Source = "Manual", Stage = "Enquiry", Priority = "Medium", CreatedAt = made, UpdatedAt = made };
        var other = new CmsSalesLead { LeadId = Guid.NewGuid(), HospitalName = "Aman Hospital", Source = "Other", Stage = "Enquiry", Priority = "Medium", CreatedAt = made, UpdatedAt = made };
        db.CmsSalesLeads.AddRange(manual, other);
        db.LeadTouches.Add(new LeadTouch { TouchId = Guid.NewGuid(), LeadId = manual.LeadId, Channel = "other", Kind = "created", RefType = "lead", RefId = manual.LeadId, At = made });
        await db.SaveChangesAsync();
        var svc = new LeadFunnelService(db, null, null, () => _now);

        await svc.WorkAsync();
        Assert.Equal("field.manual", (await db.CmsSalesLeads.FindAsync(manual.LeadId))!.FirstTouchChannel);
        Assert.Equal("other", (await db.CmsSalesLeads.FindAsync(other.LeadId))!.FirstTouchChannel);
        Assert.Equal("Field · added by hand", LeadRules.Label("field.manual"));

        var actor = new LeadActor { Name = "Sana", CanEdit = true };
        Assert.False((await svc.SetNextAsync(actor, other.LeadId, new LeadNextRequest { Channel = "nowhere" })).Ok);
        var r = await svc.SetNextAsync(actor, other.LeadId, new LeadNextRequest { Channel = "field.visit" });
        Assert.True(r.Ok, r.Message);
        Assert.Equal("field.visit", r.Data!.FirstTouch!.Channel);
        Assert.Equal(made, r.Data.FirstTouch.At);

        // A later WhatsApp message doesn't take the first touch away; it was before it.
        db.LeadTouches.Add(new LeadTouch { TouchId = Guid.NewGuid(), LeadId = other.LeadId, Channel = "whatsapp.direct", Kind = "in", RefType = "wa", RefId = Guid.NewGuid(), At = _now.AddDays(-1) });
        await db.SaveChangesAsync();
        await svc.WorkAsync();
        Assert.Equal("field.visit", (await db.CmsSalesLeads.FindAsync(other.LeadId))!.FirstTouchChannel);

        // Changing it again replaces it.
        r = await svc.SetNextAsync(actor, other.LeadId, new LeadNextRequest { Channel = "field.referral" });
        Assert.Equal("field.referral", r.Data!.FirstTouch!.Channel);
        Assert.Single(await db.LeadTouches.Where(t => t.RefType == "manual").ToListAsync());
    }
}
