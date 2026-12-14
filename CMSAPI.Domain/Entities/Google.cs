namespace CMSAPI.Domain.Entities;

// CMS → Google (Analytics, Google Ads, Search Console, lead forms). Tables from CMSDatabase script 37.

public class GoogleAccount
{
    public Guid AccountId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Site { get; set; }
    public string? ClientId { get; set; }
    public string? ClientSecretEnc { get; set; }
    public string? RefreshTokenEnc { get; set; }
    public string? SignedInEmail { get; set; }
    public DateTime? SignedInAt { get; set; }
    public string? Ga4PropertyId { get; set; }
    public string? Ga4PropertyName { get; set; }
    public string? AdsCustomerId { get; set; }
    public string? AdsLoginCustomerId { get; set; }
    public string? AdsAccountName { get; set; }
    public string? Currency { get; set; }
    public string? TimeZone { get; set; }
    public string? SearchConsoleSite { get; set; }
    public string? MeasurementId { get; set; }
    public string? AdsConversionId { get; set; }
    public string? EventLabelsJson { get; set; }
    public string? LeadKeyEnc { get; set; }
    public DateTime? LastLeadAt { get; set; }
    public string? OutcomesJson { get; set; }
    public DateTime? LastOutcomeAt { get; set; }
    public string? LastOutcomeError { get; set; }
    public string? LastReadError { get; set; }
    // Business profile (44_CMSDatabase_Business_Profiles.sql)
    public string? BusinessAccountName { get; set; }
    public string? BusinessLocationName { get; set; }
    public string? BusinessLocationTitle { get; set; }
    public bool IsActive { get; set; } = true;
    public int SortOrder { get; set; }
    public Guid? UpdatedByUserId { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public class GoogleLead
{
    public Guid GoogleLeadId { get; set; }
    public Guid AccountId { get; set; }
    public Guid LeadId { get; set; }
    public string Source { get; set; } = "web";
    public string? ExternalLeadId { get; set; }
    public string? FormId { get; set; }
    public string? FormName { get; set; }
    public string? CampaignId { get; set; }
    public string? CampaignName { get; set; }
    public string? AdGroupId { get; set; }
    public string? Keyword { get; set; }
    public string? Gclid { get; set; }
    public string? Gbraid { get; set; }
    public string? Wbraid { get; set; }
    public string? UtmSource { get; set; }
    public string? UtmMedium { get; set; }
    public string? UtmCampaign { get; set; }
    public string? LandingPage { get; set; }
    public string? AnswersJson { get; set; }
    public DateTime ReceivedAt { get; set; }
}

public class GoogleConversionUpload
{
    public Guid UploadId { get; set; }
    public Guid AccountId { get; set; }
    public Guid GoogleLeadId { get; set; }
    public string Stage { get; set; } = string.Empty;
    public string ConversionActionId { get; set; } = string.Empty;
    public string Status { get; set; } = "sent";
    public string? RequestId { get; set; }
    public string? Error { get; set; }
    public int Attempts { get; set; } = 1;
    public DateTime SentAt { get; set; }
}

// Reviews and indexing (47_CMSDatabase_Google_Reviews_Indexing.sql)

public class GoogleReview
{
    public Guid ReviewId { get; set; }
    public Guid AccountId { get; set; }
    public string Brand { get; set; } = string.Empty;
    public string ReviewName { get; set; } = string.Empty;
    public string? ReviewerName { get; set; }
    public byte Stars { get; set; }
    public string? Comment { get; set; }
    public string Language { get; set; } = "en";
    public DateTime WrittenAt { get; set; }
    public DateTime EditedAt { get; set; }
    public string? ReplyText { get; set; }
    public DateTime? ReplyAt { get; set; }
    public string? RepliedBy { get; set; }
    public bool IsAutoReply { get; set; }
    /// <summary>New / Draft / NeedsPerson / Replied / Skipped</summary>
    public string Status { get; set; } = "New";
    public string? NeedsPersonReason { get; set; }
    public bool Urgent { get; set; }
    public string? DraftText { get; set; }
    public string? DraftBy { get; set; }
    public DateTime? DraftAt { get; set; }
    public string? Error { get; set; }
    public DateTime? CheckedAt { get; set; }
    public DateTime FirstSeenAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public class GoogleReviewSettings
{
    public int SettingsId { get; set; } = 1;
    public bool AutoOn { get; set; }
    public DateTime? OnSince { get; set; }
    public byte MinStars { get; set; } = 4;
    public int MaxPerDay { get; set; } = 20;
    public string? SignOffDoctorDekho { get; set; }
    public string? SignOffNexEagle { get; set; }
    public string? UpdatedByName { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public class GoogleIndexCheck
{
    public Guid CheckId { get; set; }
    public Guid AccountId { get; set; }
    public string Site { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    /// <summary>new / busy / sitemap / asked</summary>
    public string Why { get; set; } = "sitemap";
    public string? Verdict { get; set; }
    public string? CoverageState { get; set; }
    public string? IndexingState { get; set; }
    public string? RobotsState { get; set; }
    public string? FetchState { get; set; }
    public string? GoogleCanonical { get; set; }
    public string? UserCanonical { get; set; }
    public DateTime? LastCrawlAt { get; set; }
    public int Impressions { get; set; }
    public DateTime? CheckedAt { get; set; }
    public string? Error { get; set; }
    public DateTime FirstSeenAt { get; set; }
}

public class GoogleSitemapRow
{
    public Guid SitemapId { get; set; }
    public Guid AccountId { get; set; }
    public string Site { get; set; } = string.Empty;
    public string Path { get; set; } = string.Empty;
    public DateTime? LastSubmitted { get; set; }
    public DateTime? LastRead { get; set; }
    public bool IsPending { get; set; }
    public int Errors { get; set; }
    public int Warnings { get; set; }
    public long? Submitted { get; set; }
    public DateTime CheckedAt { get; set; }
}
