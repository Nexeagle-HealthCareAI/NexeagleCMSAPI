using System;

namespace CMSAPI.Domain.Entities;

/// <summary>
/// A prospective B2B hospital client tracked in the CMS marketing team's sales pipeline.
/// Completely separate from HospitalLead (patient leads inside already-onboarded hospitals).
/// Stages (script 68): Enquiry → Talking → Demo booked → Demo done → Onboarding → Live → Paying, or Lost (see LeadStages).
/// </summary>
public class CmsSalesLead
{
    public Guid LeadId { get; set; }

    public string HospitalName { get; set; } = string.Empty;
    public string? ContactName { get; set; }
    public string? Mobile { get; set; }
    public string? Email { get; set; }
    public string? City { get; set; }
    public string? State { get; set; }

    /// <summary>Cold Call | WhatsApp | Website | Referral | Event | Partner | Other</summary>
    public string Source { get; set; } = "Manual";

    /// <summary>Enquiry | Talking | Demo booked | Demo done | Onboarding | Live | Paying | Lost (LeadStages).</summary>
    public string Stage { get; set; } = "Enquiry";

    /// <summary>High | Medium | Low</summary>
    public string Priority { get; set; } = "Medium";

    public string? Notes { get; set; }
    public string? LeadNumber { get; set; }
    public string FacilityType { get; set; } = "HOSPITAL";
    public int BedCount { get; set; } = 0;
    
    // UTM / Attribution
    public string? UtmSource { get; set; }
    public string? UtmMedium { get; set; }
    public string? UtmCampaign { get; set; }
    public string? UtmAdId { get; set; }
    
    // AI Metrics
    public int AiIntentScore { get; set; } = 50;
    public string? AiPersonaSummary { get; set; }
    
    // Sales Data
    public decimal DealValue { get; set; } = 0.00m;
    public string? LostReason { get; set; }

    public Guid? AssignedToUserId { get; set; }
    public Guid? CreatedByUserId { get; set; }

    // Opt-out / DND
    /// <summary>
    /// When true the lead has opted out of all automated WhatsApp messages (e.g. replied "STOP").
    /// The drip worker skips any lead with this flag set.
    /// </summary>
    public bool IsDndEnabled { get; set; } = false;

    // Soft delete — preserves follow-up audit trail
    public bool IsDeleted { get; set; } = false;
    public DateTime? DeletedAt { get; set; }

    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    // Navigation
    // Lead funnel (68_CMSDatabase_Lead_Funnel.sql)
    /// <summary>hospital, clinic, diagnostic, doctor.</summary>
    public string? Kind { get; set; }
    /// <summary>Comma separated: 1HMS, 1Rad, Doctor Dekho.</summary>
    public string? Products { get; set; }
    /// <summary>Where it first came from (LeadChannels), e.g. whatsapp.ad; detail is the campaign, ad, link code or page.</summary>
    public string? FirstTouchChannel { get; set; }
    public string? FirstTouchDetail { get; set; }
    public DateTime? FirstTouchAt { get; set; }
    /// <summary>The last thing that brought it back (a form, an ad click, a broadcast reply, a drive link).</summary>
    public string? LastTouchChannel { get; set; }
    public string? LastTouchDetail { get; set; }
    public DateTime? LastTouchAt { get; set; }
    /// <summary>The last message or call either way.</summary>
    public DateTime? LastContactAt { get; set; }
    /// <summary>The hospital (product database) or doctor this lead became.</summary>
    public Guid? HospitalId { get; set; }
    public Guid? DoctorId { get; set; }
    /// <summary>The diagnostic centre on 1Rad this lead became (its HospitalId in 1RadAPI).</summary>
    public Guid? RadCentreId { get; set; }
    public DateTime? DemoAt { get; set; }
    public DateTime? StageAt { get; set; }
    public string? NextStep { get; set; }
    public DateTime? NextStepAt { get; set; }
    /// <summary>Set when a lead in Enquiry or Talking has had no contact for 14 days; cleared by the next contact.</summary>
    public DateTime? GoneQuietAt { get; set; }

    public CmsUser? AssignedTo { get; set; }
    public ICollection<CmsSalesLeadFollowUp> FollowUps { get; set; } = new List<CmsSalesLeadFollowUp>();
}
