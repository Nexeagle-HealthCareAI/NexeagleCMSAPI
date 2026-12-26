using System;

namespace CMSAPI.Domain.Entities;

// Lead funnel for hospitals and doctors (68_CMSDatabase_Lead_Funnel.sql).

/// <summary>One stage move of a lead: by a person, by Claude or by a CMS rule.</summary>
public class LeadStageEvent
{
    public Guid EventId { get; set; }
    public Guid LeadId { get; set; }
    public string? FromStage { get; set; }
    public string ToStage { get; set; } = string.Empty;
    public DateTime At { get; set; }
    public string ByName { get; set; } = string.Empty;
    /// <summary>Set when the CMS moved it by itself (replied, linked, first-patient, listed, paid, renamed …).</summary>
    public string? Rule { get; set; }
    public string? Reason { get; set; }
}

/// <summary>One contact with a lead on any channel, for its timeline and its first and last touch.</summary>
public class LeadTouch
{
    public Guid TouchId { get; set; }
    public Guid LeadId { get; set; }
    /// <summary>LeadChannels key, e.g. whatsapp.ad, instagram.dm, website.search, field.call.</summary>
    public string Channel { get; set; } = string.Empty;
    /// <summary>in, out, auto, form, call, visit, join, created.</summary>
    public string Kind { get; set; } = string.Empty;
    public string? Detail { get; set; }
    /// <summary>What the row came from: wa, social, google, sociallead, drive, followup, lead.</summary>
    public string RefType { get; set; } = string.Empty;
    public Guid RefId { get; set; }
    public DateTime At { get; set; }
}

/// <summary>A question or objection in a lead's message, sorted into a topic (69_CMSDatabase_Lead_Asked.sql).</summary>
public class LeadAsked
{
    public Guid AskedId { get; set; }
    public Guid LeadId { get; set; }
    public string Channel { get; set; } = string.Empty;
    /// <summary>LeadAskedRules.Topics key.</summary>
    public string Topic { get; set; } = string.Empty;
    /// <summary>The message with names, phone numbers, emails and links taken out.</summary>
    public string Question { get; set; } = string.Empty;
    /// <summary>wa or social.</summary>
    public string RefType { get; set; } = string.Empty;
    public Guid RefId { get; set; }
    public DateTime At { get; set; }
}
