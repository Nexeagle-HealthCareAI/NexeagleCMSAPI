using System.Text.Json;
using System.Text.RegularExpressions;

namespace CMSAPI.Application.Services;

/// <summary>
/// Brand Studio rules, with no database: which searches are questions worth answering, how a question is scored,
/// how an enquiry is matched to a question (by words only; no message text is kept), each channel's limits, and the
/// checks every answer and channel post must pass (no promises, no doses, no phone numbers on Google).
/// </summary>
public static class StudioRules
{
    public static readonly string[] Brands = { "doctordekho", "nexeagle" };
    public static readonly string[] QuestionStatuses = { "New", "Writing", "Review", "Approved", "Done", "Skipped" };

    /// <summary>How a channel post gets out: Social → Compose, Google's API, or copied and posted by hand.</summary>
    public sealed record Channel(string Id, string Label, string Way, int Max, int TitleMax, string Hint);

    public static readonly Channel[] Channels =
    {
        new("facebook", "Facebook", "compose", 3000, 0, "A short post: the answer in plain words, then the link. Goes to Social → Compose for a picture and approval."),
        new("instagram", "Instagram", "compose", 2200, 0, "A caption for a picture or reel: the answer in a few lines, up to 30 hashtags. Links in captions are not clickable: say \"link in bio\"."),
        new("gbp", "Google Business Profile", "google", 1500, 0, "A short update for the Google listing, with a Book or Learn more button to the page. No phone numbers in the text (Google rejects them)."),
        new("reddit", "Reddit", "copy", 4000, 300, "A helpful post for a local or health subreddit: a clear title, the answer, no sales talk. Posted by hand."),
        new("quora", "Quora", "copy", 4000, 0, "An answer to the same question on Quora, in the first person of the team. Posted by hand."),
        new("linkedin", "LinkedIn", "copy", 3000, 0, "A professional post: what was asked, the answer, why it matters. Posted by hand."),
        new("substack", "Substack", "copy", 4000, 200, "A short article: a title and the answer with a little more depth. Posted by hand."),
        new("youtube", "YouTube Short", "copy", 1000, 100, "A script of about 60 seconds (around 150 words) with a title, to be recorded. Posted by hand."),
        new("googleads", "Google Ads", "copy", 400, 0, "Three headlines of up to 30 characters and two descriptions of up to 90, for an ad a person sets up. Nothing is spent from here."),
    };

    public static Channel? ChannelOf(string id) => Channels.FirstOrDefault(c => c.Id == id);

    private static readonly Regex QuestionWords = new(
        @"^(what|how|why|when|which|who|whom|where|can|could|should|is|are|does|do|will|kya|kaise|kaisa|kyon|kyu|kyun|kab|kitna|kitne|kitni|kaun|kahan|kis)\b|\b(symptoms?|treatment|causes?|cure|cost|price|charges?|fees?|ilaj|ilaaj|lakshan|upay|kharcha|ke liye|kaise|kya hai|in hindi|meaning|side effects?|diet|test|tests|vs)\b|\?",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly HashSet<string> Navigational = new() { "doctor", "nearme", "hospital", "lab", "brand" };

    /// <summary>A search worth answering as a question: phrased as one, or an information, how-to or cost search.</summary>
    public static bool IsQuestion(string text, string? intent) =>
        !string.IsNullOrWhiteSpace(text) && text.Trim().Length is >= 8 and <= 300
        && !Navigational.Contains(intent ?? string.Empty)
        && (QuestionWords.IsMatch(text) || intent is "info" or "howto" or "cost");

    public static string Normalize(string text) =>
        Regex.Replace(text.Trim().TrimEnd('?', '.', '!').ToLowerInvariant(), @"\s+", " ");

    /// <summary>"kidney stone ka ilaj" → "Kidney stone ka ilaj?" when it reads as a question; otherwise as searched.</summary>
    public static string Display(string text)
    {
        var t = Regex.Replace(text.Trim(), @"\s+", " ").TrimEnd('.', '!');
        if (t.Length == 0) return t;
        t = char.ToUpperInvariant(t[0]) + t[1..];
        return t.EndsWith('?') ? t : t + "?";
    }

    public static bool IsHealth(string brand, string text) =>
        brand == "doctordekho" && !Regex.IsMatch(text, @"\b(software|app|hms|billing|crm|login|nexeagle)\b", RegexOptions.IgnoreCase);

    /// <summary>Monthly demand and how often enquiries asked; asking counts more (one enquiry ≈ 20 searches).</summary>
    public static int Score(long? searches, int asked) => (int)Math.Min(100_000, (searches ?? 0) / 5 + asked * 20L);

    private static readonly HashSet<string> Stop = new(StringComparer.OrdinalIgnoreCase)
    {
        "what", "how", "why", "when", "which", "who", "where", "can", "could", "should", "does", "will", "kya", "kaise", "kaisa", "kyon", "kyun",
        "kab", "kitna", "kitne", "kitni", "kaun", "kahan", "the", "for", "and", "with", "from", "near", "best", "doctor", "doctors", "hospital",
        "cost", "price", "hindi", "in", "me", "mein", "hai", "hota", "hoti", "karna", "kare", "liye", "treatment", "symptoms", "ilaj", "ilaaj",
        "purnia", "purnea", "kishanganj", "araria", "katihar", "forbesganj", "bihar", "india", "this", "that", "your", "about", "after", "before",
    };

    /// <summary>The words an enquiry must contain to be about the same thing (at most three of the most telling ones).</summary>
    public static List<string> MatchWords(string normalized) =>
        Regex.Split(normalized, @"[^\p{L}\p{N}]+")
            .Where(w => w.Length >= 4 && !Stop.Contains(w))
            .Distinct().OrderByDescending(w => w.Length).Take(3).ToList();

    public static bool Matches(IReadOnlyCollection<string> words, string lowerText) =>
        words.Count > 0 && words.All(w => Regex.IsMatch(lowerText, $@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(w)}"));

    // ── checks ───────────────────────────────────────────────────────────────

    private static readonly Regex Promise = new(
        @"\b(guarantee[ds]?|100\s?%|permanent(ly)? cure|guaranteed cure|no side effects?|cheapest|number\s?1|no\.\s?1|miracle|sabse (accha|achha|best)|pakka ilaj|risk[- ]free)\b|100\s?%",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Soft = new(@"\b(best|cures?|cured)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Dose = new(@"\b\d+(\.\d+)?\s?(mg|mcg|ml|iu|units?)\b|\b(twice|thrice|once) (a|daily|per) day\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex PhoneNumber = new(@"(\+?91[\s-]?)?\b[6-9]\d{4}[\s-]?\d{5}\b", RegexOptions.Compiled);
    private static readonly Regex Hashtag = new(@"#[\p{L}\p{N}_]+", RegexOptions.Compiled);
    private static readonly Regex Url = new(@"https?://\S+", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Things that must change before an answer or post can go out (hard) and things to look at (soft).</summary>
    public sealed class Problems
    {
        public List<string> Must { get; } = new();
        public List<string> Should { get; } = new();
        public bool Ok => Must.Count == 0;
    }

    public static Problems CheckAnswer(string? body, bool health)
    {
        var p = new Problems();
        var t = (body ?? string.Empty).Trim();
        if (t.Length < 80) p.Must.Add("Write the answer: at least a few sentences.");
        if (t.Length > 4000) p.Must.Add("The answer can be at most 4,000 characters.");
        Common(t, health, p);
        if (health && !Regex.IsMatch(t, @"\b(doctor|daktar|डॉक्टर)\b", RegexOptions.IgnoreCase))
            p.Should.Add("Say when to see a doctor.");
        return p;
    }

    private static void Common(string t, bool health, Problems p)
    {
        if (Promise.Match(t) is { Success: true } m) p.Must.Add($"Remove \"{m.Value}\": no promises or claims of being the best.");
        else if (Soft.Match(t) is { Success: true } s) p.Should.Add($"Check \"{s.Value}\": it must not read as a claim or a promise.");
        if (health && Dose.Match(t) is { Success: true } d) p.Must.Add($"Remove \"{d.Value}\": doses are for a doctor to decide.");
    }

    public sealed class Piece
    {
        public string? Title { get; init; }
        public string Body { get; init; } = string.Empty;
        public List<string> Headlines { get; init; } = new();
        public List<string> Descriptions { get; init; } = new();
    }

    public static Problems CheckPiece(string channel, Piece x, bool health)
    {
        var p = new Problems();
        var c = ChannelOf(channel);
        if (c == null) { p.Must.Add("There is no such channel."); return p; }
        var body = (x.Body ?? string.Empty).Trim();
        if (channel == "googleads")
        {
            var heads = x.Headlines.Select(h => h.Trim()).Where(h => h.Length > 0).ToList();
            var descs = x.Descriptions.Select(h => h.Trim()).Where(h => h.Length > 0).ToList();
            if (heads.Count < 3) p.Must.Add("Write three headlines.");
            if (descs.Count < 2) p.Must.Add("Write two descriptions.");
            foreach (var h in heads.Where(h => h.Length > 30)) p.Must.Add($"Headline \"{h}\" is {h.Length} characters; Google allows 30.");
            foreach (var h in descs.Where(h => h.Length > 90)) p.Must.Add($"A description is {h.Length} characters; Google allows 90.");
            Common(string.Join(" ", heads.Concat(descs)), health, p);
            return p;
        }
        if (body.Length == 0) p.Must.Add("Write the post.");
        if (body.Length > c.Max) p.Must.Add($"{c.Label} takes at most {c.Max:N0} characters here; this is {body.Length:N0}.");
        if (c.TitleMax > 0)
        {
            var title = (x.Title ?? string.Empty).Trim();
            if (title.Length == 0) p.Must.Add("Give it a title.");
            if (title.Length > c.TitleMax) p.Must.Add($"The title can be at most {c.TitleMax} characters.");
        }
        Common(body + " " + x.Title, health, p);
        switch (channel)
        {
            case "gbp" when PhoneNumber.IsMatch(body):
                p.Must.Add("Take the phone number out: Google rejects posts with phone numbers (the listing shows it already).");
                break;
            case "instagram":
                var tags = Hashtag.Matches(body).Count;
                if (tags > 30) p.Must.Add($"Instagram allows 30 hashtags; this has {tags}.");
                if (Url.IsMatch(body)) p.Should.Add("Links in Instagram captions are not clickable: say \"link in bio\".");
                break;
            case "youtube":
                var words = Regex.Split(body, @"\s+").Count(w => w.Length > 0);
                if (words > 180) p.Should.Add($"About {words} words is longer than 60 seconds; aim for 150.");
                break;
            case "reddit" when Url.Matches(body).Count > 1:
                p.Should.Add("Reddit communities dislike several links: keep one.");
                break;
        }
        return p;
    }

    public static string? WriteExtra(Piece x) =>
        x.Headlines.Count == 0 && x.Descriptions.Count == 0 ? null
            : JsonSerializer.Serialize(new { headlines = x.Headlines.Select(h => h.Trim()).ToList(), descriptions = x.Descriptions.Select(h => h.Trim()).ToList() });

    public static (List<string> Headlines, List<string> Descriptions) ReadExtra(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return (new(), new());
        try
        {
            var doc = JsonDocument.Parse(json).RootElement;
            List<string> L(string n) => doc.TryGetProperty(n, out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray().Select(e => e.GetString() ?? string.Empty).ToList() : new();
            return (L("headlines"), L("descriptions"));
        }
        catch (JsonException) { return (new(), new()); }
    }

    /// <summary>What the writer (a person or Claude) must keep to, shown with every brief.</summary>
    public static List<string> Guidance(bool health) => health
        ? new()
        {
            "General information only: no diagnosis, no medicine names with doses, no promises of a cure.",
            "Say plainly when to see a doctor, and that an emergency needs a hospital at once.",
            "Write in simple words; Hinglish is fine where the search was Hinglish.",
            "Name where the facts come from (the Health Wiki article, or WHO, ICMR, NHS, or a medical body) in the sources box.",
            "Link to the Doctor Dekho page for the town or the speciality; never name or rank doctors.",
        }
        : new()
        {
            "Only facts that are on nexeagle.com or that the team gave: no invented features, numbers or customers.",
            "No prices unless the team has published them.",
            "No claims of being the best or the cheapest.",
        };
}
