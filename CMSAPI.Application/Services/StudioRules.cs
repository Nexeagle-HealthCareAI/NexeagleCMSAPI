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
    public sealed record Channel(string Id, string Label, string Way, int Max, int TitleMax, string Hint, string? OnlyBrand = null)
    {
        public bool For(string brand) => OnlyBrand == null || OnlyBrand == brand;
    }

    public static readonly string[] Kinds = { "question", "idea" };

    /// <summary>The Content Planner's pillars and voices (ContentPlannerRules), kept the same here.</summary>
    public static readonly string[] Pillars = { "proof", "vita", "doctors", "patients", "founder", "data" };
    public static readonly string[] Voices = { "founder", "nexeagle", "doctordekho" };

    public const int XPost = 280, XThread = 6, YouTubeTags = 15, ReelCaption = 2200;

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
        new("x", "X", "copy", 1700, 0, "One post of up to 280 characters, or a thread of up to 6: put a line with --- between posts. Posted by hand.", "nexeagle"),
        new("wachannel", "WhatsApp Channel", "copy", 1000, 0, "An update for the WhatsApp Channel, up to 1,000 characters, with no link in the first line. Posted by hand.", "nexeagle"),
        new("ytvideo", "YouTube video", "copy", 4000, 100, "A longer video: a title of up to 100 characters, the description (up to 4,000 here) and up to 15 tags, recorded from the answer. Posted by hand.", "nexeagle"),
        new("reel", "Instagram Reel script", "copy", 1200, 100, "A Reel to record: the hook said in the first 3 seconds as the title, then 3 to 5 beats, one a line, and a caption of up to 2,200 characters. Posted by hand.", "nexeagle"),
    };

    public static IEnumerable<Channel> ChannelsFor(string brand) => Channels.Where(c => c.For(brand));

    /// <summary>The Content Planner platform each channel goes out on (none for Google Ads).</summary>
    public static string? PlannerPlatform(string channel) => channel switch
    {
        "reel" => "instagram",
        "ytvideo" => "youtube",
        "googleads" => null,
        _ => channel,
    };

    /// <summary>X: the posts of a thread, split at lines of ---.</summary>
    public static List<string> ThreadPosts(string body) =>
        Regex.Split(body ?? string.Empty, @"^\s*-{3,}\s*$", RegexOptions.Multiline).Select(t => t.Trim()).Where(t => t.Length > 0).ToList();

    /// <summary>Reel: the beats, one a line.</summary>
    public static List<string> Beats(string body) =>
        (body ?? string.Empty).Split('\n').Select(t => t.Trim()).Where(t => t.Length > 0).ToList();

    public static Channel? ChannelOf(string id) => Channels.FirstOrDefault(c => c.Id == id);

    private static readonly Regex QuestionWords = new(
        @"^(what|how|why|when|which|who|whom|where|can|could|should|is|are|does|do|will|kya|kaise|kaisa|kyon|kyu|kyun|kab|kitna|kitne|kitni|kaun|kahan|kis)\b|\b(symptoms?|treatment|causes?|cure|cost|price|charges?|fees?|ilaj|ilaaj|lakshan|upay|kharcha|ke liye|kaise|kya hai|in hindi|meaning|side effects?|diet|test|tests|vs)\b|\?",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly HashSet<string> Navigational = new() { "doctor", "nearme", "hospital", "lab", "brand" };

    /// <summary>A search worth answering as a question: phrased as one, or an information, how-to or cost search.</summary>
    /// <summary>
    /// A search is kept only when it is phrased as a question, or an information, how-to or cost search of at least three
    /// words. Short searches with no question words are names or brands ("Atif akram"), not questions to answer.
    /// </summary>
    public static bool IsQuestion(string text, string? intent)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Trim().Length is < 8 or > 300 || Navigational.Contains(intent ?? string.Empty)) return false;
        if (QuestionWords.IsMatch(text)) return true;
        var words = Regex.Split(text.Trim(), @"\s+").Length;
        return intent is "info" or "howto" or "cost" && words >= 3 && !LooksLikeName(text);
    }

    /// <summary>Every word capitalised and nothing else: a person's or a place's name.</summary>
    public static bool LooksLikeName(string text)
    {
        var words = Regex.Split(text.Trim(), @"\s+").Where(w => w.Length > 0).ToList();
        return words.Count is >= 1 and <= 4 && words.All(w => Regex.IsMatch(w, @"^(dr\.?|[A-Z][a-z]+\.?)$"));
    }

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

    /// <summary>An idea keeps its own wording: tidied spaces, a capital first letter, no question mark added.</summary>
    public static string DisplayIdea(string text)
    {
        var t = Regex.Replace(text.Trim(), @"\s+", " ");
        return t.Length == 0 ? t : char.ToUpperInvariant(t[0]) + t[1..];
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

    private static readonly Regex Hms = new(@"\b1\s?hms\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex FreeWord = new(@"\b(free|free of cost|no cost|muft|muft mein|zero cost)\b|मुफ्त|फ्री", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Rupees = new(@"(₹|rs\.?|inr|rupees?)\s?([\d,]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex DoctorDekho = new(@"\bdoctor\s?dekho\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Charge = new(@"\b(fee|fees|charge[sd]?|paid|subscription|per (month|year)|cost[s]?)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// NexEagle's prices, as the team set them: 1HMS is up to ₹12,000 a year and is never free; Doctor Dekho is free for
    /// life for doctors. Checked sentence by sentence.
    /// </summary>
    public static void PriceRules(string t, Problems p)
    {
        foreach (var sentence in Regex.Split(t, @"(?<=[.!?।])\s+|\n+"))
        {
            if (Hms.IsMatch(sentence))
            {
                if (FreeWord.Match(sentence) is { Success: true } f && !Regex.IsMatch(sentence, @"free\s+(demo|trial)", RegexOptions.IgnoreCase))
                    p.Must.Add($"1HMS is not free (\"{f.Value}\"): it is up to ₹12,000 a year.");
                foreach (Match m in Rupees.Matches(sentence))
                    if (decimal.TryParse(m.Groups[2].Value.Replace(",", ""), out var amount) && amount != 12000m)
                        p.Should.Add($"Check \"{m.Value}\": 1HMS is up to ₹12,000 a year.");
            }
            if (DoctorDekho.IsMatch(sentence) && !FreeWord.IsMatch(sentence) && Charge.Match(sentence) is { Success: true } c)
                p.Should.Add($"Check \"{c.Value}\": Doctor Dekho is free for life for doctors.");
        }
    }

    private static void Common(string t, bool health, Problems p)
    {
        if (!health) PriceRules(t, p);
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
        /// <summary>YouTube video tags.</summary>
        public List<string> Tags { get; init; } = new();
        /// <summary>Reel caption.</summary>
        public string? Caption { get; init; }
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
            case "x":
                var posts = ThreadPosts(body);
                if (posts.Count > XThread) p.Must.Add($"A thread here is at most {XThread} posts; this has {posts.Count}.");
                for (var i = 0; i < posts.Count; i++)
                    if (posts[i].Length > XPost)
                        p.Must.Add(posts.Count == 1 ? $"An X post is at most {XPost} characters; this is {posts[i].Length}. Split it into a thread with ---."
                            : $"Post {i + 1} of the thread is {posts[i].Length} characters; X allows {XPost}.");
                break;
            case "wachannel":
                var first = body.Split('\n').FirstOrDefault() ?? string.Empty;
                if (Url.IsMatch(first)) p.Must.Add("Move the link out of the first line: the channel preview should read as a message.");
                break;
            case "ytvideo":
                var tagList = x.Tags.Select(t => t.Trim().TrimStart('#')).Where(t => t.Length > 0).ToList();
                if (tagList.Count > YouTubeTags) p.Must.Add($"YouTube takes up to {YouTubeTags} tags here; this has {tagList.Count}.");
                if (string.Join(",", tagList).Length > 500) p.Must.Add("The tags together can be at most 500 characters.");
                if (tagList.Count == 0) p.Should.Add("Add a few tags people would search for.");
                break;
            case "reel":
                var beats = Beats(body);
                if (beats.Count < 3 || beats.Count > 5) p.Should.Add($"A Reel works best with 3 to 5 beats; this has {beats.Count}.");
                var cap = (x.Caption ?? string.Empty).Trim();
                if (cap.Length == 0) p.Must.Add("Write the caption.");
                if (cap.Length > ReelCaption) p.Must.Add($"The caption can be at most {ReelCaption:N0} characters; this is {cap.Length:N0}.");
                if (Hashtag.Matches(cap).Count > 30) p.Must.Add("Instagram allows 30 hashtags.");
                if (Url.IsMatch(cap)) p.Should.Add("Links in Instagram captions are not clickable: say \"link in bio\".");
                Common(cap, health, p);
                break;
        }
        return p;
    }

    public static string? WriteExtra(Piece x)
    {
        var tags = x.Tags.Select(t => t.Trim().TrimStart('#')).Where(t => t.Length > 0).ToList();
        var caption = string.IsNullOrWhiteSpace(x.Caption) ? null : x.Caption.Trim();
        if (x.Headlines.Count == 0 && x.Descriptions.Count == 0 && tags.Count == 0 && caption == null) return null;
        if (tags.Count > 0 || caption != null)
            return JsonSerializer.Serialize(new { tags, caption });
        return JsonSerializer.Serialize(new { headlines = x.Headlines.Select(h => h.Trim()).ToList(), descriptions = x.Descriptions.Select(h => h.Trim()).ToList() });
    }

    public static (List<string> Headlines, List<string> Descriptions) ReadExtra(string? json)
    {
        var e = ReadAll(json);
        return (e.Headlines, e.Descriptions);
    }

    public static Piece ReadAll(string? json, string? title = null, string body = "")
    {
        if (string.IsNullOrWhiteSpace(json)) return new Piece { Title = title, Body = body };
        try
        {
            var doc = JsonDocument.Parse(json).RootElement;
            List<string> L(string n) => doc.TryGetProperty(n, out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray().Select(e => e.GetString() ?? string.Empty).ToList() : new();
            var caption = doc.TryGetProperty("caption", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
            return new Piece { Title = title, Body = body, Headlines = L("headlines"), Descriptions = L("descriptions"), Tags = L("tags"), Caption = caption };
        }
        catch (JsonException) { return new Piece { Title = title, Body = body }; }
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
            "Prices only as published: Doctor Dekho is free for life for doctors; 1HMS is up to ₹12,000 a year. Never call 1HMS free.",
            "No claims of being the best or the cheapest.",
        };
}
