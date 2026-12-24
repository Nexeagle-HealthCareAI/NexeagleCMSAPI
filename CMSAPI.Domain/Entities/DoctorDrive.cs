namespace CMSAPI.Domain.Entities;

// Marketing → 1,000-doctor drive (60_CMSDatabase_Doctor_Drive.sql).

public class DriveSettings
{
    public int SettingsId { get; set; } = 1;
    /// <summary>Digits with the country code, as wa.me takes them.</summary>
    public string? WaNumber { get; set; }
    public string? PageUrl { get; set; }
    public int Target { get; set; } = 1000;
    public DateOnly? StartsOn { get; set; }
    public string? UpdatedByName { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public class DriveLink
{
    public Guid LinkId { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Platform { get; set; } = string.Empty;
    public Guid? ContentId { get; set; }
    public string? Label { get; set; }
    /// <summary>whatsapp (a chat with "JOIN code" typed) or page (the drive page with utm tags).</summary>
    public string Opens { get; set; } = "whatsapp";
    public string? CreatedByName { get; set; }
    public DateTime CreatedAt { get; set; }
}

public class DriveJoin
{
    public Guid JoinId { get; set; }
    /// <summary>whatsapp or form.</summary>
    public string Via { get; set; } = "whatsapp";
    public string? Code { get; set; }
    public string? Platform { get; set; }
    public Guid? ContactId { get; set; }
    public Guid? LeadId { get; set; }
    public DateTime JoinedAt { get; set; }
}
