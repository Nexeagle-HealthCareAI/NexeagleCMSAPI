using System.Globalization;

namespace CMSAPI.Application.Models;

// Marketing → Content Planner (script 58): the Content Playbook's pieces by week and platform, the weekly rhythm of
// slots, series and the pillar mix. A piece is a content-plan record (KeywordContent), so Keywords → Content plan
// shows the same pieces. Uses keywords.view to read and keywords.edit to write.

public static class ContentPlannerRules
{
    public static readonly TimeSpan India = TimeSpan.FromHours(5.5);

    /// <summary>The playbook's six pillars, with their share of pieces (per cent).</summary>
    public static readonly (string Key, string Name, int Target)[] Pillars =
    {
        ("proof", "Proof from the ground", 25),
        ("vita", "Vita in action", 25),
        ("doctors", "Doctors' practice", 20),
        ("patients", "Patients and Doctor Dekho", 10),
        ("founder", "Founder journey", 15),
        ("data", "Data and research", 5),
    };

    /// <summary>Platforms in the order the week shows them, and how each goes out today (direct: the CMS posts it).</summary>
    public static readonly (string Key, string Label, string Mode)[] Platforms =
    {
        ("linkedin", "LinkedIn", "hand"),
        ("instagram", "Instagram", "direct"),
        ("facebook", "Facebook", "direct"),
        ("youtube", "YouTube", "hand"),
        ("wachannel", "WhatsApp Channel", "hand"),
        ("quora", "Quora", "hand"),
        ("x", "X", "hand"),
        ("reddit", "Reddit", "hand"),
        ("substack", "Substack", "hand"),
        ("gbp", "Google Business", "direct"),
    };

    public static readonly string[] Voices = { "founder", "nexeagle", "doctordekho" };
    public static readonly string[] ChannelStatuses = { "draft", "review", "approved", "scheduled", "posted", "skipped" };
    public static readonly string[] Modes = { "direct", "hand" };

    public const int MaxTitle = 300;
    public const int MaxMainText = 20_000;
    public const int MaxTheme = 200;
    public const int MaxNote = 300;

    public static bool IsPillar(string? p) => p != null && Pillars.Any(x => x.Key == p);
    public static bool IsPlatform(string? p) => p != null && Platforms.Any(x => x.Key == p);
    public static string PlatformLabel(string p) => Platforms.FirstOrDefault(x => x.Key == p).Label ?? p;
    public static string DefaultMode(string p) => Platforms.FirstOrDefault(x => x.Key == p).Mode ?? "hand";

    public static DateTime IndiaNow(DateTime utc) => utc + India;
    public static DateOnly IndiaDay(DateTime utc) => DateOnly.FromDateTime(utc + India);

    /// <summary>The Monday of the week a day falls in.</summary>
    public static DateOnly WeekStartOf(DateOnly day) => day.AddDays(-(((int)day.DayOfWeek + 6) % 7));

    /// <summary>1 = Monday … 7 = Sunday.</summary>
    public static int IsoDay(DateOnly day) => ((int)day.DayOfWeek + 6) % 7 + 1;

    /// <summary>An India date and time as UTC.</summary>
    public static DateTime ToUtc(DateOnly day, TimeOnly time) => DateTime.SpecifyKind(day.ToDateTime(time) - India, DateTimeKind.Utc);

    /// <summary>"2027-01-04T10:30" or "2027-01-04 10:30" (India time) as UTC; null when empty; throws on nonsense.</summary>
    public static DateTime? ParseIndia(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var t = text.Trim().Replace(' ', 'T');
        if (DateTime.TryParseExact(t, new[] { "yyyy-MM-ddTHH:mm", "yyyy-MM-ddTHH:mm:ss" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out var local))
            return DateTime.SpecifyKind(local - India, DateTimeKind.Utc);
        throw new FormatException($"\"{text}\" is not a date and time. Use yyyy-MM-ddTHH:mm in India time, e.g. 2027-01-04T10:30.");
    }

    public static string IndiaText(DateTime utc) => (DateTime.SpecifyKind(utc, DateTimeKind.Utc) + India).ToString("yyyy-MM-ddTHH:mm", CultureInfo.InvariantCulture);
}

public class ContentActor
{
    public Guid? UserId { get; set; }
    public bool CanEdit { get; set; }
    public bool ViaClaude { get; set; }
}

// ── The week ─────────────────────────────────────────────────────────────────────────────────────

public class PlannerWeekDto
{
    public DateOnly WeekStart { get; set; }
    public string? Theme { get; set; }
    public string? RecordingAt { get; set; }
    public string? RecordingNote { get; set; }
    public List<DateOnly> Days { get; set; } = new();
    public List<PlannerRowDto> Rows { get; set; } = new();
    /// <summary>Pieces of this week with no platform time yet.</summary>
    public List<PlannerCardDto> Unscheduled { get; set; } = new();
    public int Slots { get; set; }
    public int SlotsFilled { get; set; }
    public int Review { get; set; }
    public int Scheduled { get; set; }
    public int ByHandDue { get; set; }
}

public class PlannerRowDto
{
    public string Platform { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public List<PlannerCellDto> Cells { get; set; } = new();
}

public class PlannerCellDto
{
    public DateOnly Day { get; set; }
    public List<PlannerCardDto> Pieces { get; set; } = new();
    public List<PlannerSlotDto> EmptySlots { get; set; } = new();
}

public class PlannerCardDto
{
    public Guid ContentId { get; set; }
    public Guid? ChannelId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? Pillar { get; set; }
    public string? Voice { get; set; }
    public string? Series { get; set; }
    public string? Time { get; set; }
    public string? Format { get; set; }
    public string Stage { get; set; } = "idea";
    public string? Status { get; set; }
    public string? Mode { get; set; }
}

public class PlannerSlotDto
{
    public Guid SlotId { get; set; }
    public string Time { get; set; } = string.Empty;
    public string Format { get; set; } = string.Empty;
    public string? Voice { get; set; }
}

// ── One piece ────────────────────────────────────────────────────────────────────────────────────

public class PlannerPieceDto
{
    public Guid ContentId { get; set; }
    public string Site { get; set; } = "nexeagle";
    public string Kind { get; set; } = "social";
    public string Title { get; set; } = string.Empty;
    public string Stage { get; set; } = "idea";
    public string? Pillar { get; set; }
    public Guid? SeriesId { get; set; }
    public string? SeriesName { get; set; }
    public string? Voice { get; set; }
    public DateOnly? WeekStart { get; set; }
    public string? MainText { get; set; }
    public string? RecordingNote { get; set; }
    public Guid? OwnerUserId { get; set; }
    public DateOnly? DueDate { get; set; }
    public string? Url { get; set; }
    public List<PlannerChannelDto> Channels { get; set; } = new();
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public class PlannerChannelDto
{
    public Guid ChannelId { get; set; }
    public string Platform { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    /// <summary>India time, yyyy-MM-ddTHH:mm; null when not scheduled.</summary>
    public string? When { get; set; }
    public string Mode { get; set; } = "hand";
    public string Status { get; set; } = "draft";
    public string? PostUrl { get; set; }
    public DateTime? PostedAt { get; set; }
}

public class PlannerPieceSave
{
    public string? Site { get; set; }
    public string? Kind { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? Stage { get; set; }
    public string? Pillar { get; set; }
    public Guid? SeriesId { get; set; }
    public string? Voice { get; set; }
    public DateOnly? WeekStart { get; set; }
    public string? MainText { get; set; }
    public string? RecordingNote { get; set; }
    public Guid? OwnerUserId { get; set; }
    public DateOnly? DueDate { get; set; }
    /// <summary>The platforms, as a whole: a platform left out is taken off the piece (unless it was posted).</summary>
    public List<PlannerChannelSave>? Channels { get; set; }
}

public class PlannerChannelSave
{
    public string Platform { get; set; } = string.Empty;
    /// <summary>India time, yyyy-MM-ddTHH:mm.</summary>
    public string? When { get; set; }
    public string? Mode { get; set; }
    public string? Status { get; set; }
}

public class PlannerPostedSave
{
    public string Url { get; set; } = string.Empty;
}

// ── Weeks, slots, series, mix ────────────────────────────────────────────────────────────────────

public class PlannerWeekSave
{
    public string? Theme { get; set; }
    public string? RecordingAt { get; set; }
    public string? RecordingNote { get; set; }
}

public class PlannerSlotDtoFull
{
    public Guid SlotId { get; set; }
    public int DayOfWeek { get; set; }
    public string Time { get; set; } = string.Empty;
    public string Platform { get; set; } = string.Empty;
    public string Format { get; set; } = string.Empty;
    public string? Voice { get; set; }
    public bool IsActive { get; set; }
}

public class PlannerSlotSave
{
    public int DayOfWeek { get; set; }
    public string Time { get; set; } = string.Empty;
    public string Platform { get; set; } = string.Empty;
    public string Format { get; set; } = string.Empty;
    public string? Voice { get; set; }
    public bool IsActive { get; set; } = true;
}

public class PlannerSeriesDto
{
    public Guid SeriesId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Pillar { get; set; }
    public string? Platforms { get; set; }
    public string? Rhythm { get; set; }
    public bool IsActive { get; set; }
    public int Planned { get; set; }
    public int Posted { get; set; }
}

public class PlannerSeriesSave
{
    public string Name { get; set; } = string.Empty;
    public string? Pillar { get; set; }
    public string? Platforms { get; set; }
    public string? Rhythm { get; set; }
    public bool IsActive { get; set; } = true;
}

public class PlannerMixDto
{
    public string Month { get; set; } = string.Empty;
    public int Pieces { get; set; }
    public int WithoutPillar { get; set; }
    public List<PlannerPillarDto> Pillars { get; set; } = new();
    public List<PlannerSeriesDto> Series { get; set; } = new();
    public int SlotsInMonth { get; set; }
    public int SlotsFilled { get; set; }
    public int ByFounder { get; set; }
    public int ByHandWaiting { get; set; }
}

public class PlannerPillarDto
{
    public string Key { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public int Count { get; set; }
    public int Share { get; set; }
    public int Target { get; set; }
}
