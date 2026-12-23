namespace CMSAPI.Application.Models;

// The website's live chat as the connector shows it (ChatHub, LiveChatTools).

public class LiveChatMessageDto
{
    public Guid MessageId { get; set; }
    /// <summary>Visitor, Team (a person in the CMS) or Vita (AI, replied through Claude).</summary>
    public string From { get; set; } = string.Empty;
    public string Text { get; set; } = string.Empty;
    public DateTime SentAtUtc { get; set; }
}

public class LiveChatSummaryDto
{
    public Guid SessionId { get; set; }
    public string? VisitorName { get; set; }
    public string? VisitorEmail { get; set; }
    public DateTime StartedAtUtc { get; set; }
    public string LastFrom { get; set; } = string.Empty;
    public string LastText { get; set; } = string.Empty;
    public DateTime LastAtUtc { get; set; }
    /// <summary>The visitor wrote last and nobody has answered yet.</summary>
    public bool WaitingForAnswer { get; set; }
    /// <summary>A person on the team has replied in this chat: Vita no longer answers there.</summary>
    public bool TakenOverByTeam { get; set; }
    public bool VisitorOnline { get; set; }
}

public class LiveChatDto : LiveChatSummaryDto
{
    public string Status { get; set; } = "Active";
    public List<LiveChatMessageDto> Messages { get; set; } = new();
}
