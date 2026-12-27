namespace CMSAPI.Application.Models;

// Marketing → 1,000-doctor drive (60_CMSDatabase_Doctor_Drive.sql). Rules in DriveRules.

public class DriveActor
{
    public Guid? UserId { get; set; }
    public string Name { get; set; } = string.Empty;
    /// <summary>keywords.edit: make links and change the settings.</summary>
    public bool CanEdit { get; set; }
    public bool ViaClaude { get; set; }
}

public class DriveSettingsDto
{
    public string? WaNumber { get; set; }
    public string? PageUrl { get; set; }
    public int Target { get; set; } = 1000;
    public DateOnly? StartsOn { get; set; }
    public string? UpdatedBy { get; set; }
    /// <summary>The reply to JOIN as set in WhatsApp → Auto-replies, and whether auto-replies are on.</summary>
    public string? JoinReply { get; set; }
    public bool AutoRepliesOn { get; set; }
}

public class DriveSettingsSave
{
    public string? WaNumber { get; set; }
    public string? PageUrl { get; set; }
    public int? Target { get; set; }
    public DateOnly? StartsOn { get; set; }
}

public class DriveCountRow
{
    public string Key { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public int Joined { get; set; }
    public int Demo { get; set; }
    public int Live { get; set; }
    /// <summary>The post whose link brought the most joins.</summary>
    public string? Best { get; set; }
}

public class DriveJoinDto
{
    public Guid JoinId { get; set; }
    public string Who { get; set; } = string.Empty;
    public string Via { get; set; } = "whatsapp";
    public string? Code { get; set; }
    public string? Platform { get; set; }
    public string PlatformLabel { get; set; } = string.Empty;
    public string? City { get; set; }
    public string? State { get; set; }
    /// <summary>Waiting / Talking / Demo / Live / Lost</summary>
    public string Stage { get; set; } = "Waiting";
    public Guid? ContactId { get; set; }
    public Guid? LeadId { get; set; }
    public DateTime JoinedAt { get; set; }
}

public class DriveOverviewDto
{
    public int Target { get; set; }
    public DateOnly? StartsOn { get; set; }
    public int Joined { get; set; }
    public int Demo { get; set; }
    public int Live { get; set; }
    /// <summary>Joined on WhatsApp and nobody on the team has answered yet.</summary>
    public int Waiting { get; set; }
    public List<DriveCountRow> Platforms { get; set; } = new();
    public List<DriveCountRow> States { get; set; } = new();
    public int NoState { get; set; }
    /// <summary>Joins by the product their lead wants (1HMS, 1Rad, Doctor Dekho, NexMarket); a lead can want several.</summary>
    public List<DriveCountRow> Products { get; set; } = new();
    public List<DriveJoinDto> Latest { get; set; } = new();
}

public class DriveLinkDto
{
    public Guid LinkId { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Platform { get; set; } = string.Empty;
    public string PlatformLabel { get; set; } = string.Empty;
    public Guid? ContentId { get; set; }
    public string? PieceTitle { get; set; }
    public string? Label { get; set; }
    public string Opens { get; set; } = "whatsapp";
    /// <summary>The link to share; null while the WhatsApp number or the page is not set.</summary>
    public string? Url { get; set; }
    public int Joined { get; set; }
    public int Live { get; set; }
    public string? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; }
}

public class DriveLinkSave
{
    public string Platform { get; set; } = string.Empty;
    public Guid? ContentId { get; set; }
    public string? Label { get; set; }
    /// <summary>whatsapp (the default) or page.</summary>
    public string? Opens { get; set; }
}
