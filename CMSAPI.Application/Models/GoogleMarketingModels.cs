namespace CMSAPI.Application.Models;

// Marketing → Google: Business Profile reviews, Ads suggestions and indexing checks (script 47).

public class GoogleReviewDto
{
    public Guid ReviewId { get; set; }
    public string Brand { get; set; } = string.Empty;
    public string? ReviewerName { get; set; }
    public int Stars { get; set; }
    /// <summary>The reviewer's own words (Google's translation left out).</summary>
    public string? Comment { get; set; }
    /// <summary>en / hi / hinglish / other</summary>
    public string Language { get; set; } = "en";
    public DateTime WrittenAt { get; set; }
    public string? Reply { get; set; }
    public DateTime? ReplyAt { get; set; }
    public string? RepliedBy { get; set; }
    public bool IsAutoReply { get; set; }
    /// <summary>New / Draft / NeedsPerson / Replied / Skipped</summary>
    public string Status { get; set; } = "New";
    public string? Reason { get; set; }
    public bool Urgent { get; set; }
    public string? Draft { get; set; }
    public string? DraftBy { get; set; }
    public string? Error { get; set; }
    public List<string> Must { get; set; } = new();
    public List<string> Should { get; set; } = new();
}

public class GoogleReviewCounts
{
    public int Waiting { get; set; }
    public int Urgent { get; set; }
    public int AutoReplied30 { get; set; }
    public int Total { get; set; }
    public double? Average { get; set; }
}

public class GoogleReviewSettingsDto
{
    public bool AutoOn { get; set; }
    public DateTime? OnSince { get; set; }
    public int MinStars { get; set; } = 4;
    public int MaxPerDay { get; set; } = 20;
    public string? SignOffDoctorDekho { get; set; }
    public string? SignOffNexEagle { get; set; }
    public string? UpdatedBy { get; set; }
}

public class GoogleReviewSample
{
    public string Review { get; set; } = string.Empty;
    public int Stars { get; set; }
    public string Reply { get; set; } = string.Empty;
    public bool Auto { get; set; }
}

public class GoogleReviewsDto
{
    public List<GoogleReviewDto> Items { get; set; } = new();
    public GoogleReviewCounts Counts { get; set; } = new();
    public GoogleReviewSettingsDto Settings { get; set; } = new();
    /// <summary>Which brands have a Business Profile location linked (doctordekho, nexeagle).</summary>
    public List<string> Linked { get; set; } = new();
    /// <summary>What is missing before reviews can be read, in plain words.</summary>
    public string? Problem { get; set; }
    public DateTime? ReadAt { get; set; }
    /// <summary>How replies read, from made-up reviews, so the team sees what the switch would post.</summary>
    public List<GoogleReviewSample> Samples { get; set; } = new();
}

public class GoogleReviewReplyRequest { public string Text { get; set; } = string.Empty; }

// ── Indexing ───────────────────────────────────────────────────────────────

public class GoogleIndexItem
{
    public string Url { get; set; } = string.Empty;
    public string Why { get; set; } = string.Empty;
    /// <summary>indexed / not-indexed / problem / unchecked</summary>
    public string State { get; set; } = "unchecked";
    public string? Coverage { get; set; }
    /// <summary>What it means and what to do, in plain words.</summary>
    public string? Plain { get; set; }
    public string? GoogleCanonical { get; set; }
    public DateTime? LastCrawlAt { get; set; }
    public DateTime? CheckedAt { get; set; }
    public int Impressions { get; set; }
    public string? Error { get; set; }
    /// <summary>Search Console's own page for this address, where a person can ask Google to index it.</summary>
    public string InspectLink { get; set; } = string.Empty;
}

public class GoogleSitemapDto
{
    public string Path { get; set; } = string.Empty;
    public DateTime? LastSubmitted { get; set; }
    public DateTime? LastRead { get; set; }
    public bool IsPending { get; set; }
    public int Errors { get; set; }
    public int Warnings { get; set; }
    public long? Submitted { get; set; }
}

public class GoogleIndexDto
{
    public Guid AccountId { get; set; }
    public string? Site { get; set; }
    public string? Problem { get; set; }
    public int Indexed { get; set; }
    public int NotIndexed { get; set; }
    public int Problems { get; set; }
    public int Unchecked { get; set; }
    public List<GoogleIndexItem> Items { get; set; } = new();
    public List<GoogleSitemapDto> Sitemaps { get; set; } = new();
    /// <summary>The sitemap the CMS would submit for this site.</summary>
    public string? ExpectedSitemap { get; set; }
    public DateTime? CheckedAt { get; set; }
}

public class GoogleInspectRequest { public string Url { get; set; } = string.Empty; }
public class GoogleSitemapRequest { public string? Url { get; set; } }

// ── Ads suggestions ────────────────────────────────────────────────────────

public class AdsWastedTerm
{
    public string Term { get; set; } = string.Empty;
    public string? Campaign { get; set; }
    public string? AdGroup { get; set; }
    public decimal Cost { get; set; }
    public long Clicks { get; set; }
    /// <summary>Phrase or exact: how to add it as a negative keyword.</summary>
    public string Match { get; set; } = "phrase";
    public string Why { get; set; } = string.Empty;
}

public class AdsNewKeyword
{
    public string Text { get; set; } = string.Empty;
    public long? Searches { get; set; }
    public string? City { get; set; }
    public decimal? HighBid { get; set; }
}

public class AdsHint
{
    public string Campaign { get; set; } = string.Empty;
    /// <summary>budget / rank / cost / noleads</summary>
    public string Kind { get; set; } = string.Empty;
    public string Text { get; set; } = string.Empty;
}

public class AdsTextIdea
{
    public Guid QuestionId { get; set; }
    public string Question { get; set; } = string.Empty;
    public List<string> Headlines { get; set; } = new();
    public List<string> Descriptions { get; set; } = new();
    public string? FitsCampaign { get; set; }
}

public class GoogleAdsAdviceDto
{
    public string Currency { get; set; } = "INR";
    public string? Problem { get; set; }
    public List<AdsWastedTerm> Wasted { get; set; } = new();
    public decimal WastedTotal { get; set; }
    public List<AdsNewKeyword> NewKeywords { get; set; } = new();
    public List<AdsHint> Hints { get; set; } = new();
    public List<AdsTextIdea> AdText { get; set; } = new();
    public DateTime? ReadAt { get; set; }
}
