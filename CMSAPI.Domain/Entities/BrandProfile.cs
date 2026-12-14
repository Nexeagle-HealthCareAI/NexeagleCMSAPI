namespace CMSAPI.Domain.Entities;

/// <summary>The facts about one brand (nexeagle, doctordekho), written once and pushed to its channels.</summary>
public class BrandProfile
{
    public string Brand { get; set; } = string.Empty;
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
    public string? HoursJson { get; set; }
    public string? BookingUrl { get; set; }
    /// <summary>Google's "write a review" link for the brand's Business Profile (metadata.newReviewUri, or pasted by a person).</summary>
    public string? ReviewUrl { get; set; }
    public Guid? UpdatedByUserId { get; set; }
    public DateTime UpdatedAt { get; set; }
}

/// <summary>Which brand a channel shows, and when the CMS last updated it.</summary>
public class BrandChannel
{
    /// <summary>whatsapp / google / facebook / instagram</summary>
    public string Channel { get; set; } = string.Empty;
    public string ChannelRef { get; set; } = string.Empty;
    public string Brand { get; set; } = string.Empty;
    public DateTime? LastAppliedAt { get; set; }
    public string? LastAppliedBy { get; set; }
    public string? LastError { get; set; }
    public DateTime UpdatedAt { get; set; }
}
