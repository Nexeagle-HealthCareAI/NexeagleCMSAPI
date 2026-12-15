namespace CMSAPI.Domain.Entities;

/// <summary>A sitemap page as the SEO monitor last read it (script 50).</summary>
public class SeoPage
{
    public string Site { get; set; } = string.Empty;
    public string Path { get; set; } = string.Empty;
    public int Status { get; set; }
    public int Ms { get; set; }
    public string? Title { get; set; }
    public string? Canonical { get; set; }
    public bool NoIndex { get; set; }
    public string? SchemaTypes { get; set; }
    /// <summary>One problem per line.</summary>
    public string? SchemaProblems { get; set; }
    public int Words { get; set; }
    /// <summary>The site's own page paths it links to, one per line.</summary>
    public string? LinksOut { get; set; }
    /// <summary>64-bit fingerprint of the page's main text, hex.</summary>
    public string? TextPrint { get; set; }
    public bool InSitemap { get; set; } = true;
    public string? Error { get; set; }
    public DateTime CheckedAt { get; set; }
    /// <summary>What the page looked like when it was last sent to IndexNow (SeoRules.ContentPrint), and when.</summary>
    public string? SentPrint { get; set; }
    public DateTime? SentAt { get; set; }
}

/// <summary>A site's IndexNow key and its last send (script 51).</summary>
public class SeoSite
{
    public string Site { get; set; } = string.Empty;
    public string IndexNowKey { get; set; } = string.Empty;
    public DateTime? IndexNowSentAt { get; set; }
    public int? IndexNowLastStatus { get; set; }
    public int? IndexNowLastCount { get; set; }
    public string? IndexNowError { get; set; }
    public int IndexNowTotal { get; set; }
}

/// <summary>One look at a site's home page (every 10 minutes, kept 30 days).</summary>
public class SeoUptimeCheck
{
    public long UptimeId { get; set; }
    public string Site { get; set; } = string.Empty;
    public DateTime At { get; set; }
    public int Status { get; set; }
    public int Ms { get; set; }
    public bool Ok { get; set; }
    public string? Error { get; set; }
}

/// <summary>Core Web Vitals of one page on phones, from PageSpeed Insights.</summary>
public class SeoVital
{
    public string Site { get; set; } = string.Empty;
    public string Path { get; set; } = string.Empty;
    public int? LcpMs { get; set; }
    public int? InpMs { get; set; }
    public decimal? Cls { get; set; }
    public string? Category { get; set; }
    public string? Source { get; set; }
    public int? Score { get; set; }
    public string? Error { get; set; }
    public DateTime CheckedAt { get; set; }
}

public class SeoReport
{
    public Guid ReportId { get; set; }
    public string Site { get; set; } = string.Empty;
    public DateOnly WeekEnd { get; set; }
    public string Text { get; set; } = string.Empty;
    public string? DataJson { get; set; }
    public DateTime CreatedAt { get; set; }
}

/// <summary>What an AI assistant answered to a question, as a person (or Claude) saw it.</summary>
public class SeoAiCheck
{
    public Guid CheckId { get; set; }
    public string Site { get; set; } = string.Empty;
    public string Question { get; set; } = string.Empty;
    public string Engine { get; set; } = string.Empty;
    public bool Mentioned { get; set; }
    public bool Cited { get; set; }
    public string? CitedUrl { get; set; }
    public string? Others { get; set; }
    public string? Note { get; set; }
    public string CheckedBy { get; set; } = string.Empty;
    public bool ViaClaude { get; set; }
    public DateTime CheckedAt { get; set; }
}

/// <summary>Hindi and Hinglish names of a Doctor Dekho condition page.</summary>
public class SiteConditionName
{
    public string Site { get; set; } = string.Empty;
    public string Slug { get; set; } = string.Empty;
    public string? Hindi { get; set; }
    public string? Hinglish { get; set; }
    public string? UpdatedBy { get; set; }
    public DateTime UpdatedAt { get; set; }
}

/// <summary>A day's snapshot of a site's health, for Manage Website → Progress (script 54).</summary>
public class SeoProgressDay
{
    public string Site { get; set; } = string.Empty;
    public DateOnly Day { get; set; }
    public int? PagesInGoogle { get; set; }
    public int? NotInGoogle { get; set; }
    public int? IndexProblems { get; set; }
    public int HealthProblems { get; set; }
    public int PagesRead { get; set; }
    public int PagesInSitemap { get; set; }
    public decimal? UpPercent { get; set; }
    public DateTime SavedAt { get; set; }
}
