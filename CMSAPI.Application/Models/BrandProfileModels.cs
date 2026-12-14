namespace CMSAPI.Application.Models;

// Marketing → Business profile (44_CMSDatabase_Business_Profiles.sql)

/// <summary>One open spell on one day. Day is MONDAY … SUNDAY; Open and Close are "HH:mm" (24-hour). A day with no row is closed.</summary>
public record DayHours(string Day, string Open, string Close);

public class ProfileActor
{
    public Guid? UserId { get; set; }
    public string Name { get; set; } = string.Empty;
    public bool CanEdit { get; set; }
    /// <summary>whatsapp.settings</summary>
    public bool CanWhatsApp { get; set; }
    /// <summary>google.connect</summary>
    public bool CanGoogle { get; set; }
    /// <summary>social.connect</summary>
    public bool CanSocial { get; set; }
}

public class BrandProfileSave
{
    public string Name { get; set; } = string.Empty;
    public string? About { get; set; }
    public string? Description { get; set; }
    public string? Category { get; set; }
    public string? Phone { get; set; }
    public string? Email { get; set; }
    public string? Website { get; set; }
    public string? AddressLine { get; set; }
    public string? Area { get; set; }
    public string? City { get; set; }
    public string? State { get; set; }
    public string? Pincode { get; set; }
    public string? Landmark { get; set; }
    public string? MapsUrl { get; set; }
    public List<DayHours> Hours { get; set; } = new();
    public string? BookingUrl { get; set; }
    /// <summary>Google's "write a review" link; Doctor Dekho asks every patient after a visit to use it.</summary>
    public string? ReviewUrl { get; set; }
}

public class BrandProfileDto : BrandProfileSave
{
    public string Brand { get; set; } = string.Empty;
    public string? UpdatedBy { get; set; }
    public DateTime UpdatedAt { get; set; }
    /// <summary>What is missing, and where it is needed.</summary>
    public List<ProfileCheckDto> Checks { get; set; } = new();
    /// <summary>Texts made from the facts: the WhatsApp auto-replies and the Instagram bio.</summary>
    public ProfileTextsDto Texts { get; set; } = new();
}

public class ProfileCheckDto
{
    public string Field { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public string Why { get; set; } = string.Empty;
}

public class ProfileTextsDto
{
    public string? HoursReply { get; set; }
    public string? AddressReply { get; set; }
    public string? BookingReply { get; set; }
    public string? InstagramBio { get; set; }
}

public class ProfileChannelDto
{
    /// <summary>whatsapp / google / facebook / instagram</summary>
    public string Channel { get; set; } = string.Empty;
    /// <summary>"marketing" for the WhatsApp number; the Google or social account id otherwise.</summary>
    public string Ref { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    /// <summary>The brand whose facts this channel shows; null until chosen.</summary>
    public string? Brand { get; set; }
    /// <summary>Why the CMS cannot read or update it now (not connected, no location chosen, …).</summary>
    public string? Problem { get; set; }
    /// <summary>The CMS can change it (false for Instagram, which apps cannot change).</summary>
    public bool Editable { get; set; }
    /// <summary>This person may update it: profiles.edit and the channel's own setting permission.</summary>
    public bool CanApply { get; set; }
    public DateTime? LastAppliedAt { get; set; }
    public string? LastAppliedBy { get; set; }
    public string? LastError { get; set; }
}

public class ProfilesOverviewDto
{
    public List<BrandProfileDto> Profiles { get; set; } = new();
    public List<ProfileChannelDto> Channels { get; set; } = new();
    public bool CanEdit { get; set; }
}

public class FieldChangeDto
{
    public string Label { get; set; } = string.Empty;
    public string? Now { get; set; }
    public string? Then { get; set; }
    /// <summary>Different now, and the update would change it.</summary>
    public bool Changes { get; set; }
}

public class ProfilePreviewDto
{
    public string Channel { get; set; } = string.Empty;
    public string Ref { get; set; } = string.Empty;
    public string? Brand { get; set; }
    public string Label { get; set; } = string.Empty;
    /// <summary>What one tap would change.</summary>
    public List<FieldChangeDto> Changes { get; set; } = new();
    /// <summary>Different, but to be changed by a person on the platform itself (with why).</summary>
    public List<FieldChangeDto> ByHand { get; set; } = new();
    public string? ByHandNote { get; set; }
    public string? Problem { get; set; }
    /// <summary>Where to change it by hand (Instagram app, Google Business Profile, …).</summary>
    public string? OpenUrl { get; set; }
}

public class ProfileBrandRequest
{
    public string Brand { get; set; } = string.Empty;
}

public class GbpLocationDto
{
    public string Name { get; set; } = string.Empty;
    public string? AccountName { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? Address { get; set; }
}

public class GbpChooseRequest
{
    public string Name { get; set; } = string.Empty;
    public string? AccountName { get; set; }
    public string? Title { get; set; }
}
