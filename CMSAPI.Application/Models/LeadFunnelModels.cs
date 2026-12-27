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
    /// <summary>Who owns the lead; with ClearOwner, nobody.</summary>
    public Guid? OwnerId { get; set; }
    public bool ClearOwner { get; set; }
    /// <summary>Where the lead first came from, set by a person (a LeadRules.Channels key), for leads the CMS could not place.</summary>
    public string? Channel { get; set; }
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
    /// <summary>Questions and objections sorted into topics in this run.</summary>
    public int Asked { get; set; }
}

// ── Marketing → Leads screens (phase 2) ─────────────────────────────────────

/// <summary>Who counts: leads that first came in between From and To (India dates), with the filters.</summary>
public sealed class LeadQuery
{
    public DateOnly? From { get; set; }
    public DateOnly? To { get; set; }
    /// <summary>first (where they found NexEagle) or last (what made them act).</summary>
    public string Credit { get; set; } = "first";
    public string? Channel { get; set; }
    public string? Kind { get; set; }
    public string? Product { get; set; }
    public string? Town { get; set; }
    /// <summary>A user id, "me" or "none".</summary>
    public string? Owner { get; set; }
    /// <summary>Channels: channel, or campaign (the channel with its campaign, ad, link code or page).</summary>
    public string GroupBy { get; set; } = "channel";
}

public sealed class LeadStageCount
{
    public string Stage { get; set; } = string.Empty;
    public int Reached { get; set; }
    /// <summary>% of the stage before that reached this one; null for Enquiry.</summary>
    public int? MovedOnPct { get; set; }
}

public sealed class LeadLostRow
{
    public string StageLeft { get; set; } = string.Empty;
    public int Lost { get; set; }
    public string? TopReason { get; set; }
}

public sealed class LeadDurationRow
{
    public string From { get; set; } = string.Empty;
    public string To { get; set; } = string.Empty;
    public double? MedianDays { get; set; }
    public int Leads { get; set; }
}

public sealed class LeadFunnelDto
{
    public DateOnly From { get; set; }
    public DateOnly To { get; set; }
    public string Credit { get; set; } = "first";
    public List<LeadStageCount> Stages { get; set; } = new();
    public string? BiggestDrop { get; set; }
    public int Enquiries { get; set; }
    public int PreviousEnquiries { get; set; }
    public int Demos { get; set; }
    public int Live { get; set; }
    public int Paying { get; set; }
    public decimal PayingValue { get; set; }
    public double? MedianEnquiryToDemoDays { get; set; }
    public List<LeadLostRow> Lost { get; set; } = new();
    public List<LeadDurationRow> Durations { get; set; } = new();
    public int GoneQuiet { get; set; }
}

public sealed class LeadChannelRow
{
    public string Key { get; set; } = string.Empty;
    public string Channel { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public string? Detail { get; set; }
    public int Enquiries { get; set; }
    public int Talking { get; set; }
    public int Demos { get; set; }
    public int Live { get; set; }
    public int Paying { get; set; }
    public int ToDemoPct { get; set; }
    public double ToPayingPct { get; set; }
}

/// <summary>What a paid channel cost in the period, and what it brought.</summary>
public sealed class LeadPaidRow
{
    public string Key { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public List<string> Channels { get; set; } = new();
    /// <summary>Null when the CMS can't see the spend (not connected).</summary>
    public decimal? Spend { get; set; }
    public string? Note { get; set; }
    public int Enquiries { get; set; }
    public int Demos { get; set; }
    public int Paying { get; set; }
    public decimal? PerDemo { get; set; }
    public decimal? PerPaying { get; set; }
}

public sealed class LeadChannelsDto
{
    public DateOnly From { get; set; }
    public DateOnly To { get; set; }
    public string Credit { get; set; } = "first";
    public string GroupBy { get; set; } = "channel";
    public List<LeadChannelRow> Rows { get; set; } = new();
    public LeadChannelRow Total { get; set; } = new();
    public List<LeadPaidRow> Paid { get; set; } = new();
}

public sealed class LeadCardDto
{
    public Guid LeadId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Kind { get; set; }
    public int? Beds { get; set; }
    public string? Town { get; set; }
    public string? Channel { get; set; }
    public string? ChannelLabel { get; set; }
    public string Stage { get; set; } = string.Empty;
    public int DaysInStage { get; set; }
    public DateTime? DemoAt { get; set; }
    public string? NextStep { get; set; }
    public DateTime? NextStepAt { get; set; }
    public Guid? OwnerId { get; set; }
    public string? Owner { get; set; }
    public bool GoneQuiet { get; set; }
    /// <summary>Their last message has had no reply from the team yet; since when.</summary>
    public DateTime? WaitingSince { get; set; }
    public string? LostReason { get; set; }
    public DateTime? LastContactAt { get; set; }
}

public sealed class LeadColumnDto
{
    public string Stage { get; set; } = string.Empty;
    public int Count { get; set; }
    public List<LeadCardDto> Cards { get; set; } = new();
}

public sealed class LeadTodayDto
{
    /// <summary>Leads whose last message has waited more than 15 minutes for the team.</summary>
    public List<LeadCardDto> Waiting { get; set; } = new();
    /// <summary>Demos today and tomorrow (India time).</summary>
    public List<LeadCardDto> DemosSoon { get; set; } = new();
    /// <summary>Demos whose time has passed: was it done?</summary>
    public List<LeadCardDto> DemoCheck { get; set; } = new();
    public int GoneQuiet { get; set; }
    /// <summary>Payments of linked hospitals and 1Rad centres waiting for approval.</summary>
    public int PaymentsWaiting { get; set; }
    public int Total => Waiting.Count + DemosSoon.Count + DemoCheck.Count + (GoneQuiet > 0 ? 1 : 0) + (PaymentsWaiting > 0 ? 1 : 0);
}

public sealed class LeadBoardQuery
{
    public string? Search { get; set; }
    public string? Owner { get; set; }
    public string? Channel { get; set; }
    public bool Quiet { get; set; }
    public bool NeedsReply { get; set; }
    public bool ShowLost { get; set; }
    public int PerStage { get; set; } = 40;
}

public sealed class LeadBoardDto
{
    public List<LeadColumnDto> Columns { get; set; } = new();
    public LeadTodayDto Today { get; set; } = new();
}

/// <summary>A call, visit or note logged on a lead from its page.</summary>
public sealed class LeadLogRequest
{
    /// <summary>call, visit or note.</summary>
    public string Kind { get; set; } = "call";
    public string Text { get; set; } = string.Empty;
}

/// <summary>What happened to a demo whose time passed.</summary>
public sealed class LeadDemoOutcomeRequest
{
    /// <summary>done, moved or no-show.</summary>
    public string Outcome { get; set; } = string.Empty;
    /// <summary>The new time, for moved.</summary>
    public DateTime? DemoAt { get; set; }
}

// ── What people ask (phase 3) ───────────────────────────────────────────────

public sealed class LeadAskedQuery
{
    public DateOnly? From { get; set; }
    public DateOnly? To { get; set; }
    /// <summary>A channel or an area (whatsapp, instagram, facebook).</summary>
    public string? Channel { get; set; }
    public string? Kind { get; set; }
    public string? Product { get; set; }
    /// <summary>Only this topic, with more examples.</summary>
    public string? Topic { get; set; }
}

public sealed class LeadAskedExample
{
    public string Question { get; set; } = string.Empty;
    public string Channel { get; set; } = string.Empty;
    public string ChannelLabel { get; set; } = string.Empty;
    public DateTime At { get; set; }
    public Guid LeadId { get; set; }
    public string Stage { get; set; } = string.Empty;
}

public sealed class LeadAskedTopic
{
    public string Topic { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    /// <summary>Messages about it in the period.</summary>
    public int Count { get; set; }
    /// <summary>Different leads who asked.</summary>
    public int Leads { get; set; }
    /// <summary>Messages in the period before, as long.</summary>
    public int Previous { get; set; }
    /// <summary>Of the leads who asked, how many are now lost.</summary>
    public int LostAfter { get; set; }
    public Dictionary<string, int> ByArea { get; set; } = new();
    public List<LeadAskedExample> Examples { get; set; } = new();
}

public sealed class LeadAskedDto
{
    public DateOnly From { get; set; }
    public DateOnly To { get; set; }
    public int Messages { get; set; }
    public int Leads { get; set; }
    public List<LeadAskedTopic> Topics { get; set; } = new();
}

// ── Results back to Meta (phase 4) ──────────────────────────────────────────

public sealed class MetaOutcomeRun
{
    public int Sent { get; set; }
    public int Failed { get; set; }
    public int Skipped { get; set; }
}

public sealed class MetaResultRow
{
    public string Path { get; set; } = string.Empty;
    public string Stage { get; set; } = string.Empty;
    public string EventName { get; set; } = string.Empty;
    public int Sent { get; set; }
    public int Failed { get; set; }
    public int Skipped { get; set; }
}

public sealed class MetaResultError
{
    public Guid LeadId { get; set; }
    public string Lead { get; set; } = string.Empty;
    public string Path { get; set; } = string.Empty;
    public string Stage { get; set; } = string.Empty;
    public string Error { get; set; } = string.Empty;
    public DateTime At { get; set; }
}

public sealed class MetaResultsDto
{
    public bool WhatsAppOn { get; set; }
    public bool FormsOn { get; set; }
    public bool ChatsOn { get; set; }
    /// <summary>The Facebook Pages and Instagram accounts and their datasets.</summary>
    public List<MetaChatDataset> ChatDatasets { get; set; } = new();
    /// <summary>Hospital and doctor leads with a Messenger or Instagram chat.</summary>
    public int ChatLeads { get; set; }
    public string? WaDatasetId { get; set; }
    public string? CrmDatasetId { get; set; }
    /// <summary>WhatsApp → Setup has the account id and token.</summary>
    public bool WhatsAppConnected { get; set; }
    /// <summary>Facebook and Instagram accounts that can send form results (not Doctor Dekho's).</summary>
    public List<string> FormAccounts { get; set; } = new();
    public DateTime? LastSentAt { get; set; }
    public string? LastError { get; set; }
    public DateTime? LastErrorAt { get; set; }
    /// <summary>Leads that came from a click-to-WhatsApp ad (with Meta's click id) and from Meta lead forms.</summary>
    public int WhatsAppLeads { get; set; }
    public int FormLeads { get; set; }
    /// <summary>The last 30 days, by path and stage.</summary>
    public List<MetaResultRow> Rows { get; set; } = new();
    public List<MetaResultError> Errors { get; set; } = new();
    /// <summary>What each stage is sent as, by path.</summary>
    public Dictionary<string, Dictionary<string, string>> EventNames { get; set; } = new();
}

public sealed class MetaChatDataset
{
    public string Account { get; set; } = string.Empty;
    /// <summary>messenger or instagram.</summary>
    public string Channel { get; set; } = string.Empty;
    public string OwnerId { get; set; } = string.Empty;
    public string? DatasetId { get; set; }
}

public sealed class MetaResultsSave
{
    public bool? ChatsOn { get; set; }
    public bool? WhatsAppOn { get; set; }
    public bool? FormsOn { get; set; }
    /// <summary>The CRM dataset id from Meta Events Manager; empty clears it.</summary>
    public string? CrmDatasetId { get; set; }
}
