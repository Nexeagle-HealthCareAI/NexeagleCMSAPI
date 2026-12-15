namespace CMSAPI.Application.Models;

// ── Rank tracking (from the Search Console figures Keywords keeps) ──────────

/// <summary>One search phrase's week, as Search Console reported it.</summary>
public class RankRow
{
    public string Query { get; set; } = string.Empty;
    public string? City { get; set; }
    public DateOnly Day { get; set; }
    public int Impressions { get; set; }
    public int Clicks { get; set; }
    public decimal? Position { get; set; }
    public string? Page { get; set; }
}

public class TownRankDto
{
    public string Town { get; set; } = string.Empty;
    public int Searches { get; set; }
    public long Impressions { get; set; }
    public long PreviousImpressions { get; set; }
    public long Clicks { get; set; }
    public decimal? Position { get; set; }
    public decimal? PreviousPosition { get; set; }
    /// <summary>Searches whose page shows in the first 3, the first page (1–10) and the second page (11–20).</summary>
    public int Top3 { get; set; }
    public int Top10 { get; set; }
    public int PageTwo { get; set; }
    public int Drops { get; set; }
    public int Gains { get; set; }
}

public class RankMoveDto
{
    public string Query { get; set; } = string.Empty;
    public string? Town { get; set; }
    public string? Page { get; set; }
    public string? PageLabel { get; set; }
    public decimal? Position { get; set; }
    public decimal? PreviousPosition { get; set; }
    public long Impressions { get; set; }
    public long PreviousImpressions { get; set; }
    /// <summary>fell-off-page-one, dropped, vanished; for gains: page-one, climbed.</summary>
    public string Kind { get; set; } = string.Empty;
    public string Plain { get; set; } = string.Empty;
    public int Priority { get; set; } = 2;
}

public class RanksDto
{
    public string Site { get; set; } = "doctordekho";
    public DateOnly? From { get; set; }
    public DateOnly? To { get; set; }
    public DateOnly? PreviousFrom { get; set; }
    public DateOnly? PreviousTo { get; set; }
    public List<TownRankDto> Towns { get; set; } = new();
    public List<RankMoveDto> Drops { get; set; } = new();
    public List<RankMoveDto> Gains { get; set; } = new();
    /// <summary>When Search Console has no figures yet.</summary>
    public string? Problem { get; set; }
}

// ── Site health ─────────────────────────────────────────────────────────────

/// <summary>What the monitor read from one page.</summary>
public class SeoPageRead
{
    public int Status { get; set; }
    public int Ms { get; set; }
    public string? Title { get; set; }
    public string? Canonical { get; set; }
    public bool NoIndex { get; set; }
    public List<string> SchemaTypes { get; set; } = new();
    public List<string> SchemaProblems { get; set; } = new();
    public int Words { get; set; }
    public List<string> LinksOut { get; set; } = new();
    public string? TextPrint { get; set; }
}

public class SeoIssueDto
{
    /// <summary>page-error, redirect, broken-link, schema, noindex, canonical, orphan, near-copy, slow, thin.</summary>
    public string Kind { get; set; } = string.Empty;
    public string Path { get; set; } = string.Empty;
    public string? OtherPath { get; set; }
    public string? Label { get; set; }
    public string Plain { get; set; } = string.Empty;
    public string Action { get; set; } = string.Empty;
    public long Impressions { get; set; }
    public int Priority { get; set; } = 3;
}

public class UptimeDto
{
    public bool Up { get; set; } = true;
    public DateTime? LastCheck { get; set; }
    public int LastMs { get; set; }
    /// <summary>Share of checks that answered, last 7 days (0–100), or null with no checks.</summary>
    public decimal? UpPercent { get; set; }
    public int Outages { get; set; }
    public DateTime? LastOutageAt { get; set; }
    public int? LastOutageMinutes { get; set; }
}

public class VitalDto
{
    public string Path { get; set; } = string.Empty;
    public string? Label { get; set; }
    public int? LcpMs { get; set; }
    public int? InpMs { get; set; }
    public decimal? Cls { get; set; }
    public string? Category { get; set; }
    public string? Source { get; set; }
    public int? Score { get; set; }
    public string Plain { get; set; } = string.Empty;
    public bool Good { get; set; }
    public DateTime CheckedAt { get; set; }
    public string? Error { get; set; }
}

/// <summary>Telling Bing (IndexNow) about new and changed pages.</summary>
public class IndexNowDto
{
    /// <summary>False on a test site: only the live addresses are sent.</summary>
    public bool Enabled { get; set; }
    public string? KeyUrl { get; set; }
    public DateTime? LastSentAt { get; set; }
    public int? LastStatus { get; set; }
    public int? LastCount { get; set; }
    public string? LastError { get; set; }
    public string Plain { get; set; } = string.Empty;
    public int Total { get; set; }
    /// <summary>Pages new or changed since they were last sent.</summary>
    public int Waiting { get; set; }
}

public class SiteHealthDto
{
    public IndexNowDto IndexNow { get; set; } = new();
    public string Site { get; set; } = "doctordekho";
    public int SitemapPages { get; set; }
    public int PagesRead { get; set; }
    public DateTime? OldestRead { get; set; }
    public UptimeDto Uptime { get; set; } = new();
    public List<VitalDto> Vitals { get; set; } = new();
    public List<SeoIssueDto> Issues { get; set; } = new();
    /// <summary>Counts by kind, for the tiles.</summary>
    public Dictionary<string, int> Counts { get; set; } = new();
}

// ── AI search ───────────────────────────────────────────────────────────────

public class AiCrawlerDto
{
    public string Bot { get; set; } = string.Empty;
    public string Owner { get; set; } = string.Empty;
    public string Use { get; set; } = string.Empty;
    public bool Allowed { get; set; }
    /// <summary>The robots.txt group that decided it ("*" or the bot's own name).</summary>
    public string Group { get; set; } = "*";
}

public class AiVisitsDto
{
    public string Engine { get; set; } = string.Empty;
    public long Sessions { get; set; }
    public long PreviousSessions { get; set; }
}

public class AiCheckDto
{
    public Guid CheckId { get; set; }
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

public class AiCheckSave
{
    public string? Site { get; set; }
    public string Question { get; set; } = string.Empty;
    public string Engine { get; set; } = string.Empty;
    public bool Mentioned { get; set; }
    public bool Cited { get; set; }
    public string? CitedUrl { get; set; }
    public string? Others { get; set; }
    public string? Note { get; set; }
}

public class AiQuestionDto
{
    public string Question { get; set; } = string.Empty;
    /// <summary>Why it is on the list: searches a month, or times asked on WhatsApp and social.</summary>
    public string Why { get; set; } = string.Empty;
    public DateTime? LastChecked { get; set; }
    public bool? LastMentioned { get; set; }
}

public class AiSearchDto
{
    public string Site { get; set; } = "doctordekho";
    public List<AiCrawlerDto> Crawlers { get; set; } = new();
    public string? RobotsError { get; set; }
    public bool LlmsTxt { get; set; }
    public int LlmsTxtStatus { get; set; }
    public List<AiVisitsDto> Visits { get; set; } = new();
    public string? VisitsProblem { get; set; }
    public List<AiQuestionDto> Questions { get; set; } = new();
    public List<AiCheckDto> Checks { get; set; } = new();
    /// <summary>Of the checks in the last 30 days: how many answers mentioned the site, and cited it.</summary>
    public int Checked { get; set; }
    public int Mentioned { get; set; }
    public int Cited { get; set; }
}

// ── Weekly report ───────────────────────────────────────────────────────────

public class SeoReportDto
{
    public Guid ReportId { get; set; }
    public string Site { get; set; } = "doctordekho";
    public DateOnly WeekEnd { get; set; }
    public string Text { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
}

// ── Condition names (Hindi and Hinglish) ───────────────────────────────────

public class ConditionNameDto
{
    public string Slug { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Hindi { get; set; }
    public string? Hinglish { get; set; }
    /// <summary>Doctor Dekho has a Hindi name for it in its own code (the CMS name replaces it when set).</summary>
    public bool BuiltIn { get; set; }
    public long Impressions { get; set; }
    public int Pages { get; set; }
    public string? UpdatedBy { get; set; }
    public DateTime? UpdatedAt { get; set; }
}

public class ConditionNameSave
{
    public string? Hindi { get; set; }
    public string? Hinglish { get; set; }
}

public class PublicConditionNameDto
{
    public string Slug { get; set; } = string.Empty;
    public string? Hindi { get; set; }
    public List<string> Hinglish { get; set; } = new();
}

// ── Progress (script 54): is the SEO work paying off, week by week ─────────────

public class ProgressTownWeekDto
{
    public string Town { get; set; } = string.Empty;
    public long Impressions { get; set; }
    public long Clicks { get; set; }
    /// <summary>Searches shown on Google's first page that week.</summary>
    public int PageOne { get; set; }
    public decimal? Position { get; set; }
}

public class ProgressWeekDto
{
    public DateOnly From { get; set; }
    public DateOnly To { get; set; }
    public List<ProgressTownWeekDto> Towns { get; set; } = new();
    /// <summary>From that week's last health snapshot; null before snapshots began or without Search Console.</summary>
    public int? PagesInGoogle { get; set; }
    public int? HealthProblems { get; set; }
    /// <summary>The day that snapshot was saved, which can be a few days after the week ends.</summary>
    public DateOnly? HealthDay { get; set; }
}

public class ProgressHeadlineDto
{
    public long Clicks { get; set; }
    public long PreviousClicks { get; set; }
    public long Impressions { get; set; }
    public long PreviousImpressions { get; set; }
    public int PageOne { get; set; }
    public int PreviousPageOne { get; set; }
    public int Top3 { get; set; }
    /// <summary>Bookings by patients who came from a Google search; null while they are not counted.</summary>
    public int? Appointments { get; set; }
    public string? AppointmentsNote { get; set; }
}

/// <summary>One area of site health, judged on its own: "good", "work" or "none" (not measured).</summary>
public class HealthAreaDto
{
    public string Key { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string State { get; set; } = "none";
    public string Big { get; set; } = string.Empty;
    public List<string> Lines { get; set; } = new();
    /// <summary>Where it is fixed: a CMS path.</summary>
    public string? Link { get; set; }
    public string? LinkLabel { get; set; }
}

public class ProgressCountDto
{
    public string Label { get; set; } = string.Empty;
    public int Count { get; set; }
}

public class ProgressWorkDto
{
    public string Key { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public int Done { get; set; }
    /// <summary>Out of how many, where the work has a known size.</summary>
    public int? Of { get; set; }
}

public class ProgressGapDto
{
    public string Title { get; set; } = string.Empty;
    public string Detail { get; set; } = string.Empty;
    public string? Link { get; set; }
    public string? LinkLabel { get; set; }
}

public class ProgressDto
{
    public string Site { get; set; } = "doctordekho";
    public string? Town { get; set; }
    /// <summary>When the SEO work began: the line on the chart.</summary>
    public DateOnly Since { get; set; }
    public DateOnly? From { get; set; }
    public DateOnly? To { get; set; }
    /// <summary>Why there are no search figures, when there are none.</summary>
    public string? SearchProblem { get; set; }
    public ProgressHeadlineDto Headline { get; set; } = new();
    public List<ProgressWeekDto> Weeks { get; set; } = new();
    public List<TownRankDto> Towns { get; set; } = new();
    public List<string> TownNames { get; set; } = new();
    public List<RankMoveDto> Drops { get; set; } = new();
    public string? DropNote { get; set; }
    public List<HealthAreaDto> Health { get; set; } = new();
    public int? NotInGoogle { get; set; }
    public List<ProgressCountDto> NotInGoogleWhy { get; set; } = new();
    public List<ProgressWorkDto> Work { get; set; } = new();
    public List<ProgressGapDto> Gaps { get; set; } = new();
}
