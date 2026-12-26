namespace CMSAPI.Application.Models;

// Lead funnel for hospitals and doctors (script 68). Stages: LeadStages; channels and "who is this": LeadRules.

/// <summary>Who is acting on a lead: a person in the CMS, Claude for them, or a CMS rule.</summary>
public sealed class LeadActor
{
    public Guid? UserId { get; set; }
    public string Name { get; set; } = "Someone";
    /// <summary>marketing.manage: move stages, set next steps, link, sort chats.</summary>
    public bool CanEdit { get; set; }
    public bool ViaClaude { get; set; }
    public string ByName => ViaClaude ? $"{Name} (via Claude)" : Name;
}

public sealed class LeadTouchInfo
{
    public string Channel { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public string? Detail { get; set; }
    public DateTime At { get; set; }
}

/// <summary>One row of a lead's timeline: a message, a form, a call, a drive join, or a stage move.</summary>
public sealed class LeadTimelineItem
{
    public DateTime At { get; set; }
    /// <summary>in, out, auto, form, call, visit, join, created, stage.</summary>
    public string Kind { get; set; } = string.Empty;
    public string? Channel { get; set; }
    public string? ChannelLabel { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? Detail { get; set; }
}

public sealed class LeadDetailDto
{
    public Guid LeadId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? ContactName { get; set; }
    public string? Phone { get; set; }
    public string? Email { get; set; }
    public string? Town { get; set; }
    public string? Kind { get; set; }
    public List<string> Products { get; set; } = new();
    public int? Beds { get; set; }
    public string Stage { get; set; } = string.Empty;
    public DateTime? StageAt { get; set; }
    public int DaysInStage { get; set; }
    public string? LostReason { get; set; }
    public string? Owner { get; set; }
    public Guid? OwnerId { get; set; }
    public LeadTouchInfo? FirstTouch { get; set; }
    public LeadTouchInfo? LastTouch { get; set; }
    public DateTime? LastContactAt { get; set; }
    public bool GoneQuiet { get; set; }
    public Guid? HospitalId { get; set; }
    public string? HospitalName { get; set; }
    public Guid? DoctorId { get; set; }
    public string? DoctorName { get; set; }
    public Guid? RadCentreId { get; set; }
    public string? RadCentreName { get; set; }
    public DateTime? DemoAt { get; set; }
    public string? NextStep { get; set; }
    public DateTime? NextStepAt { get; set; }
    public List<LeadTimelineItem> Timeline { get; set; } = new();
    /// <summary>The chats this lead has, to open them: whatsapp:&lt;contact id&gt; or social:&lt;contact id&gt;.</summary>
    public List<string> Chats { get; set; } = new();
}

public sealed class LeadMoveRequest
{
    public string Stage { get; set; } = string.Empty;
    /// <summary>Required for Lost (one of LeadStages.LostReasons) and for moving a lead back.</summary>
    public string? Reason { get; set; }
    public string? Note { get; set; }
}

public sealed class LeadNextRequest
{
    public string? NextStep { get; set; }
    public DateTime? NextStepAt { get; set; }
    /// <summary>Setting a demo time moves the lead to Demo booked if it is not there yet.</summary>
    public DateTime? DemoAt { get; set; }
    public bool ClearDemo { get; set; }
    public string? Kind { get; set; }
    public List<string>? Products { get; set; }
}

public sealed class LeadLinkRequest
{
    public Guid? HospitalId { get; set; }
    public Guid? DoctorId { get; set; }
    /// <summary>A diagnostic centre on 1Rad.</summary>
    public Guid? RadCentreId { get; set; }
}

public sealed class LeadWhoRequest
{
    /// <summary>whatsapp or social.</summary>
    public string Channel { get; set; } = "whatsapp";
    public Guid ContactId { get; set; }
    /// <summary>patient, hospital (a hospital or doctor) or other.</summary>
    public string Who { get; set; } = string.Empty;
}

public sealed class LeadWhoResult
{
    public string Who { get; set; } = string.Empty;
    public Guid? LeadId { get; set; }
    public bool LeadCreated { get; set; }
    public string? LeadStage { get; set; }
}

/// <summary>What one background run did.</summary>
public sealed class LeadWorkResult
{
    public int Touches { get; set; }
    public int Suggested { get; set; }
    public int Moved { get; set; }
    public int Linked { get; set; }
    public int GoneQuiet { get; set; }
}
