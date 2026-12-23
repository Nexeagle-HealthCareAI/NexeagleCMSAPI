using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CMSAPI.Application.Models;

namespace CMSAPI.Application.Services;

/// <summary>
/// The rules for careers on nexeagle.com (script 56), kept apart from the database so they can be tested alone:
/// what a job must have, how its web address is made, what an application must carry and which files are accepted.
/// </summary>
public static class CareerRules
{
    public const int MaxFileBytes = 5 * 1024 * 1024;
    /// <summary>Applications are removed this long after their job closes (the privacy policy says 12 months).</summary>
    public const int KeepMonthsAfterClose = 12;

    public static readonly IReadOnlyDictionary<string, string> Types = new Dictionary<string, string>
    {
        ["FullTime"] = "Full-time", ["PartTime"] = "Part-time", ["Internship"] = "Internship", ["Contract"] = "Contract",
    };

    public static readonly IReadOnlyDictionary<string, string> Modes = new Dictionary<string, string>
    {
        ["OnSite"] = "On site", ["Hybrid"] = "Hybrid", ["Remote"] = "Remote",
    };

    public static readonly IReadOnlyDictionary<string, string> Stages = new Dictionary<string, string>
    {
        ["New"] = "New", ["Shortlisted"] = "Shortlisted", ["Interview"] = "Interview", ["Offer"] = "Offer",
        ["Hired"] = "Hired", ["NotAFit"] = "Not a fit",
    };

    public static readonly string[] AskLevels = { "Required", "Optional", "Off" };

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Trimmed text, or null when empty; cut to max characters.</summary>
    public static string? T(string? s, int max)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        var t = s.Trim();
        return t.Length > max ? t[..max] : t;
    }

    /// <summary>Multi-line text: each line trimmed, empty lines and bullets removed.</summary>
    public static string? Lines(string? s, int max)
    {
        var lines = Split(s);
        if (lines.Count == 0) return null;
        var joined = string.Join("\n", lines);
        return joined.Length > max ? joined[..max] : joined;
    }

    public static List<string> Split(string? s) =>
        (s ?? string.Empty).Replace("\r", string.Empty).Split('\n')
            .Select(l => l.Trim().TrimStart('-', '•', '*', '·').Trim())
            .Where(l => l.Length > 0).ToList();

    public static List<string> Tags(string? s) =>
        (s ?? string.Empty).Split(',').Select(x => x.Trim()).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>A web address from a title: "AI/ML Marketing Intern" → "ai-ml-marketing-intern".</summary>
    public static string Slug(string? s)
    {
        var lower = (s ?? string.Empty).Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder();
        foreach (var c in lower)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            sb.Append(c is >= 'a' and <= 'z' or >= '0' and <= '9' ? c : '-');
        }
        var slug = Regex.Replace(sb.ToString(), "-+", "-").Trim('-');
        return slug.Length > 90 ? slug[..90].Trim('-') : slug;
    }

    public static CareerAsks Asks(string? json)
    {
        CareerAsks? a = null;
        if (!string.IsNullOrWhiteSpace(json)) { try { a = JsonSerializer.Deserialize<CareerAsks>(json, Json); } catch (JsonException) { } }
        return Clean(a ?? new CareerAsks());
    }

    public static CareerAsks Clean(CareerAsks a) => new()
    {
        Resume = Level(a.Resume, "Required"), Letter = Level(a.Letter, "Required"), Links = Level(a.Links, "Optional"),
        Education = Level(a.Education, "Off"), Notice = Level(a.Notice, "Off"),
    };

    private static string Level(string? v, string fallback) =>
        AskLevels.FirstOrDefault(l => string.Equals(l, v, StringComparison.OrdinalIgnoreCase)) ?? fallback;

    public static string WriteAsks(CareerAsks a) => JsonSerializer.Serialize(Clean(a), Json);

    public static List<CareerQuestion> Questions(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new();
        try { return JsonSerializer.Deserialize<List<CareerQuestion>>(json, Json) ?? new(); }
        catch (JsonException) { return new(); }
    }

    /// <summary>Extra questions, cleaned: at most 6, each with a label; ids kept or made from the label.</summary>
    public static List<CareerQuestion> CleanQuestions(IEnumerable<CareerQuestion>? qs)
    {
        var list = new List<CareerQuestion>();
        foreach (var q in qs ?? Enumerable.Empty<CareerQuestion>())
        {
            var label = T(q.Label, 200);
            if (label == null) continue;
            var id = T(q.Id, 40) ?? Slug(label);
            if (id.Length == 0 || list.Any(x => x.Id == id)) id = $"q{list.Count + 1}";
            list.Add(new CareerQuestion { Id = id, Label = label, Required = q.Required });
            if (list.Count == 6) break;
        }
        return list;
    }

    public static string? WriteQuestions(List<CareerQuestion> qs) => qs.Count == 0 ? null : JsonSerializer.Serialize(qs, Json);

    /// <summary>Open on the site: status Open and the closing date (India) not passed.</summary>
    public static bool OnSite(string status, DateOnly? closesOn, DateOnly today) =>
        status == "Open" && (closesOn == null || closesOn >= today);

    public static DateOnly IndiaToday(DateTime utcNow) => DateOnly.FromDateTime(utcNow.AddHours(5.5));

    public static string? CheckEmails(string? s, out string? cleaned)
    {
        cleaned = null;
        var parts = (s ?? string.Empty).Split(new[] { ',', ';', '\n', ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).ToList();
        if (parts.Count == 0) return null;
        if (parts.Any(p => !LooksLikeEmail(p))) return "One of the email addresses for new applications does not look right.";
        cleaned = string.Join(", ", parts.Distinct(StringComparer.OrdinalIgnoreCase).Take(8));
        return null;
    }

    public static bool LooksLikeEmail(string? e) =>
        !string.IsNullOrWhiteSpace(e) && e.Length <= 200 && Regex.IsMatch(e, @"^[^@\s]+@[^@\s]+\.[^@\s]+$");

    public static string Digits(string? s) => new((s ?? string.Empty).Where(char.IsDigit).ToArray());

    /// <summary>Checks a job before it is saved. Returns an error in words, or null.</summary>
    public static string? CheckJob(CareerJobSave s)
    {
        if (T(s.Title, 150) == null) return "Give the job a title.";
        if (T(s.Summary, 400) == null) return "Write a short summary: it shows in the list and on Google.";
        if (s.JobType != null && !Types.ContainsKey(s.JobType)) return "Type must be Full-time, Part-time, Internship or Contract.";
        if (s.WorkMode != null && !Modes.ContainsKey(s.WorkMode)) return "Way of working must be On site, Hybrid or Remote.";
        if (s.Slug != null && Slug(s.Slug).Length == 0) return "The web address needs letters or numbers.";
        return CheckEmails(s.NotifyEmails, out _);
    }

    /// <summary>What kind of file this is, from its first bytes (never from its name alone). Null when not accepted.</summary>
    public static string? FileType(CareerUpload f)
    {
        var b = f.Bytes;
        var ext = Path.GetExtension(f.FileName ?? string.Empty).ToLowerInvariant();
        if (b.Length >= 5 && b[0] == 0x25 && b[1] == 0x50 && b[2] == 0x44 && b[3] == 0x46 && b[4] == 0x2D) return "application/pdf";   // %PDF-
        if (b.Length >= 4 && b[0] == 0x50 && b[1] == 0x4B && b[2] == 0x03 && b[3] == 0x04 && ext == ".docx")
            return "application/vnd.openxmlformats-officedocument.wordprocessingml.document";
        if (b.Length >= 8 && b[0] == 0xD0 && b[1] == 0xCF && b[2] == 0x11 && b[3] == 0xE0 && ext == ".doc") return "application/msword";
        return null;
    }

    public static string Extension(string type) => type switch
    {
        "application/pdf" => ".pdf",
        "application/msword" => ".doc",
        _ => ".docx",
    };

    /// <summary>A file name that is safe to show and to send back as a download.</summary>
    public static string SafeName(string? name, string type)
    {
        var baseName = Path.GetFileNameWithoutExtension(name ?? string.Empty);
        baseName = Regex.Replace(baseName, @"[^\p{L}\p{N}\-_. ]", string.Empty).Trim();
        if (baseName.Length == 0) baseName = "file";
        if (baseName.Length > 80) baseName = baseName[..80];
        return baseName + Extension(type);
    }

    /// <summary>
    /// Checks an application against what its job asks. Returns an error in words for the applicant, or null.
    /// </summary>
    public static string? CheckApplication(CareerAsks asks, IReadOnlyList<CareerQuestion> questions, CareerApplicationForm f)
    {
        if (T(f.FullName, 150) == null) return "Give your full name.";
        if (!LooksLikeEmail(T(f.Email, 200))) return "Give an email address we can reply to.";
        var phone = Digits(f.Phone);
        if (phone.Length is < 10 or > 15) return "Give a phone number with its digits, like +91 98765 43210.";
        if (!f.Consent) return "Please agree to how we keep your application before sending it.";

        if (f.Resume == null && asks.Resume == "Required") return "Attach your résumé or CV.";
        if (f.Resume != null)
        {
            if (f.Resume.Bytes.Length > MaxFileBytes) return "Your résumé is larger than 5 MB.";
            if (FileType(f.Resume) == null) return "Your résumé must be a PDF or Word file.";
        }
        if (f.LetterFile != null)
        {
            if (f.LetterFile.Bytes.Length > MaxFileBytes) return "Your letter file is larger than 5 MB.";
            if (FileType(f.LetterFile) == null) return "Your letter file must be a PDF or Word file.";
        }
        if (asks.Letter == "Required" && T(f.Letter, 8000) == null && f.LetterFile == null) return "Write a few lines about why you want this role, or attach your letter.";
        if (asks.Links == "Required" && T(f.Links, 600) == null) return "Add your LinkedIn or portfolio link.";
        if (asks.Education == "Required" && T(f.College, 200) == null) return "Give your college and course.";
        if (asks.Education == "Required" && GradYear(f.GraduationYear) == null) return "Give your graduation year.";
        if (T(f.GraduationYear, 10) != null && GradYear(f.GraduationYear) == null) return "Graduation year should be a year, like 2027.";
        if (asks.Notice == "Required" && T(f.NoticePeriod, 100) == null) return "Say when you could start.";
        foreach (var q in questions.Where(q => q.Required))
            if (f.Answers == null || !f.Answers.TryGetValue(q.Id, out var a) || T(a, 1000) == null) return $"Please answer: {q.Label}";
        return null;
    }

    public static short? GradYear(string? s) =>
        short.TryParse(T(s, 10), out var y) && y is >= 1970 and <= 2040 ? y : null;

    /// <summary>Links, one per line, each starting with http(s); at most 4.</summary>
    public static string? CleanLinks(string? s)
    {
        var links = Split(s?.Replace(",", "\n").Replace(" ", "\n"))
            .Select(l => l.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || l.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? l : "https://" + l)
            .Where(l => Uri.TryCreate(l, UriKind.Absolute, out var u) && u.Host.Contains('.'))
            .Distinct().Take(4).ToList();
        var joined = string.Join("\n", links);
        return joined.Length == 0 ? null : joined.Length > 600 ? joined[..600] : joined;
    }

    public static string Html(string? s) => System.Net.WebUtility.HtmlEncode(s ?? string.Empty);
}
