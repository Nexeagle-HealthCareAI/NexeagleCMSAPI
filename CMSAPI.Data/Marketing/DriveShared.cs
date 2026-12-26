using CMSAPI.Application.Services;
using CMSAPI.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace CMSAPI.Data.Marketing;

/// <summary>
/// Records a doctor joining the 1,000-doctor drive (script 60): once per WhatsApp contact or website form lead, with
/// the link code and platform, and a sales lead for the team to call. Called by the WhatsApp auto-replies and the
/// website form; adds to the context and leaves saving to the caller.
/// </summary>
public static class DriveShared
{
    private static string? T(string? s, int max) => string.IsNullOrWhiteSpace(s) ? null : s.Trim().Length <= max ? s.Trim() : s.Trim()[..max];

    private static async Task<string?> PlatformAsync(CmsDbContext db, string? code, CancellationToken ct) =>
        code == null ? null
            : await db.DriveLinks.AsNoTracking().Where(l => l.Code == code).Select(l => l.Platform).FirstOrDefaultAsync(ct)
              ?? DriveRules.PlatformOfCode(code);

    /// <summary>A WhatsApp chat that opened with JOIN. Null when this contact joined already.</summary>
    public static async Task<DriveJoin?> WhatsAppAsync(CmsDbContext db, WaContact contact, string? code, DateTime now, CancellationToken ct = default)
    {
        if (await db.DriveJoins.AnyAsync(j => j.ContactId == contact.ContactId, ct)
            || db.ChangeTracker.Entries<DriveJoin>().Any(e => e.Entity.ContactId == contact.ContactId)) return null;
        var platform = await PlatformAsync(db, code, ct);

        CmsSalesLead? lead = contact.LeadId is { } lid ? await db.CmsSalesLeads.FirstOrDefaultAsync(l => l.LeadId == lid && !l.IsDeleted, ct) : null;
        if (lead == null)
        {
            var name = T(contact.Name, 150) ?? T(contact.ProfileName, 150);
            lead = new CmsSalesLead
            {
                LeadId = Guid.NewGuid(), LeadNumber = $"LEAD-{now:MMdd}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}",
                ContactName = name, HospitalName = name ?? "Doctor (WhatsApp)", Mobile = "+" + contact.Phone, Source = "WhatsApp",
                FacilityType = "CLINIC", Kind = "doctor", Products = "Doctor Dekho", Stage = LeadStages.Enquiry, StageAt = now, Priority = "High",
                UtmSource = platform, UtmMedium = "social", UtmCampaign = DriveRules.Campaign, UtmAdId = code,
                Notes = $"1,000-doctor drive: wrote \"{DriveRules.JoinText(code ?? string.Empty).Trim()}\" on WhatsApp ({DriveRules.Label(platform)}).",
                CreatedAt = now, UpdatedAt = now,
            };
            db.CmsSalesLeads.Add(lead);
            contact.LeadId = lead.LeadId;
        }
        else if (lead.UtmCampaign == null)
        {
            lead.UtmCampaign = DriveRules.Campaign;
            lead.UtmSource ??= platform;
            lead.UtmAdId ??= code;
            lead.UpdatedAt = now;
        }

        // A doctor joining the drive is a hospital or doctor lead (lead funnel, script 68).
        if (contact.WhoIs == null) { contact.WhoIs = "hospital"; contact.WhoIsBy = "CMS (1,000-doctor drive)"; contact.WhoIsAt = now; }

        var tags = (contact.Tags ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        if (!tags.Contains("doctor-drive")) { tags.Add("doctor-drive"); contact.Tags = string.Join(",", tags); }

        var join = new DriveJoin { JoinId = Guid.NewGuid(), Via = "whatsapp", Code = code, Platform = platform, ContactId = contact.ContactId, LeadId = lead.LeadId, JoinedAt = now };
        db.DriveJoins.Add(join);
        return join;
    }

    /// <summary>A website form sent with utm_campaign=1000-doctors (its sales lead is made by the form).</summary>
    public static async Task<DriveJoin?> FormAsync(CmsDbContext db, CmsSalesLead lead, string? utmContent, DateTime now, CancellationToken ct = default)
    {
        var code = T(utmContent, 20)?.ToUpperInvariant();
        if (!DriveRules.IsCode(code)) code = null;
        var platform = await PlatformAsync(db, code, ct) ?? (DriveRules.IsPlatform(lead.UtmSource) ? lead.UtmSource : null);
        lead.FacilityType = "CLINIC";
        lead.UtmAdId ??= code;
        var join = new DriveJoin { JoinId = Guid.NewGuid(), Via = "form", Code = code, Platform = platform, LeadId = lead.LeadId, JoinedAt = now };
        db.DriveJoins.Add(join);
        return join;
    }
}
