using System.Text;
using System.Text.RegularExpressions;
using CMSAPI.Application.Models;

namespace CMSAPI.Application.Services;

/// <summary>
/// An SEO check of a Health Wiki article against the phrase people search for (its main keyword). Plain rules
/// that search engines and readers reward: a clear title and description that carry the phrase, the phrase
/// early in the text, headings, enough depth, sources, and links on to Doctor Dekho's doctor and hospital
/// pages. It advises; a person decides.
/// </summary>
public static class HealthWikiSeo
{
    public sealed record Check(string Name, bool Pass, string Advice);

    public sealed class Article
    {
        public string Slug { get; set; } = string.Empty;
        public string Type { get; set; } = "MEDICAL";
        public string Title { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string Content { get; set; } = string.Empty;
        public string? References { get; set; }
        public string? CoverImageUrl { get; set; }
        public string? CoverImageAlt { get; set; }
    }

    private static readonly Regex Link = new Regex(@"\[([^\]]*)\]\(([^)\s]+)[^)]*\)", RegexOptions.Compiled);
    private static readonly Regex Heading = new Regex(@"^\s{0,3}(#{2,3})\s+(.+)$", RegexOptions.Multiline | RegexOptions.Compiled);
    private static readonly Regex Markup = new Regex(@"[#*_>`~|\[\]()!-]+", RegexOptions.Compiled);
    private static readonly Regex Sentence = new Regex(@"[.!?।]+\s", RegexOptions.Compiled);

    /// <summary>Lower case, single spaces, letters and digits only (Indian scripts keep their vowel signs).</summary>
    /// Not KeywordText.Normalize: that one cuts at 300 characters, which suits a search phrase but not a whole article.
    public static string Plain(string? text) =>
        NotWord.Replace((text ?? string.Empty).Normalize(System.Text.NormalizationForm.FormC).ToLowerInvariant(), " ").Trim();

    private static readonly Regex NotWord = new Regex(@"[^\p{L}\p{M}\p{N}]+", RegexOptions.Compiled);

    public static int Words(string? text) => KeywordText.Words(Plain(text)).Length;

    /// <summary>How many times the phrase appears, as whole words.</summary>
    public static int Count(string? text, string keyword)
    {
        var hay = " " + Plain(text) + " ";
        var needle = " " + Plain(keyword) + " ";
        if (needle.Trim().Length == 0) return 0;
        int n = 0, at = 0;
        while ((at = hay.IndexOf(needle, at, StringComparison.Ordinal)) >= 0) { n++; at += needle.Length - 1; }
        return n;
    }

    public static bool Contains(string? text, string keyword) => Count(text, keyword) > 0;

    /// <summary>Links that stay on Doctor Dekho: relative ones, or ones to a doctordekho address.</summary>
    public static int DoctorDekhoLinks(string content) =>
        Link.Matches(content).Count(m =>
        {
            var url = m.Groups[2].Value.Trim();
            if (url.StartsWith("/", StringComparison.Ordinal) && !url.StartsWith("//", StringComparison.Ordinal)) return true;
            return Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Host.Contains("doctordekho", StringComparison.OrdinalIgnoreCase);
        });

    public static List<Check> Run(Article a, string keyword)
    {
        var checks = new List<Check>();
        var kw = keyword.Trim();
        var body = a.Content ?? string.Empty;
        var plainBody = Markup.Replace(body, " ");
        var words = Words(plainBody);
        var kwWords = Math.Max(1, KeywordText.Words(Plain(kw)).Length);

        var titleLen = (a.Title ?? string.Empty).Trim().Length;
        checks.Add(new Check("Title length", titleLen >= 30 && titleLen <= 60,
            $"The title is {titleLen} characters. 30 to 60 shows in full on Google; longer ones are cut off."));
        checks.Add(new Check("Keyword in the title", Contains(a.Title, kw),
            Contains(a.Title, kw) ? $"The title carries \"{kw}\"." : $"Put \"{kw}\" in the title, near the start if it reads naturally."));

        var descLen = (a.Description ?? string.Empty).Trim().Length;
        checks.Add(new Check("Description length", descLen >= 120 && descLen <= 160,
            $"The description is {descLen} characters. 120 to 160 is what Google shows under the title."));
        checks.Add(new Check("Keyword in the description", Contains(a.Description, kw),
            Contains(a.Description, kw) ? $"The description carries \"{kw}\"." : $"Use \"{kw}\" in the description, which is the line people read before they click."));

        var opening = string.Join(' ', KeywordText.Words(Plain(plainBody)).Take(100));
        checks.Add(new Check("Keyword early", Contains(opening, kw),
            Contains(opening, kw) ? "The keyword appears in the first 100 words." : $"Say \"{kw}\" in the first paragraph, so readers and search engines see at once what the page answers."));

        var headings = Heading.Matches(body).Select(m => m.Groups[2].Value).ToList();
        checks.Add(new Check("Subheadings", headings.Count >= 3,
            $"{headings.Count} subheading{(headings.Count == 1 ? "" : "s")} (## or ###). Three or more help readers scan, e.g. symptoms, causes, treatment, when to see a doctor."));
        var kwInHeading = headings.Any(h => Contains(h, kw) || KeywordText.Words(Plain(kw)).All(w => Plain(h).Contains(w, StringComparison.Ordinal)));
        checks.Add(new Check("Keyword in a subheading", kwInHeading,
            kwInHeading ? "A subheading carries the keyword." : $"Use \"{kw}\" (or its words) in at least one subheading."));

        var minWords = a.Type == "MEDICAL" ? 800 : 500;
        checks.Add(new Check("Depth", words >= minWords,
            $"{words} words. Articles that rank for health questions usually run to {minWords} or more, covering the questions people ask."));

        var density = words == 0 ? 0 : 100.0 * Count(plainBody, kw) * kwWords / words;
        var densityOk = density >= 0.5 && density <= 2.5;
        checks.Add(new Check("Keyword use", densityOk,
            $"The keyword makes up {density:0.0}% of the words. Around 0.5 to 2.5% reads naturally; much more looks like stuffing, much less may miss the search."));

        var faq = Regex.IsMatch(body, @"(?im)^\s{0,3}#{2,3}\s+.*(faq|frequently asked|questions|सवाल|प्रश्न)");
        checks.Add(new Check("Questions answered", faq,
            faq ? "There is a questions section." : "Add a short \"Frequently asked questions\" section with the questions people type, each answered in two or three sentences."));

        var ddLinks = DoctorDekhoLinks(body);
        checks.Add(new Check("Links to Doctor Dekho", ddLinks >= 2,
            $"{ddLinks} link{(ddLinks == 1 ? "" : "s")} to Doctor Dekho pages. Link to the matching specialist list or doctors (e.g. /doctors?speciality=...) so readers can book, and search engines see the connection."));

        var hasRefs = !string.IsNullOrWhiteSpace(a.References);
        checks.Add(new Check("Sources", hasRefs || a.Type != "MEDICAL",
            hasRefs ? "Sources are listed." : a.Type == "MEDICAL" ? "Medical articles need sources (one per line), e.g. ICMR, WHO or a review paper." : "Sources are optional for a sector update."));

        if (!string.IsNullOrWhiteSpace(a.CoverImageUrl))
            checks.Add(new Check("Cover image text", !string.IsNullOrWhiteSpace(a.CoverImageAlt),
                string.IsNullOrWhiteSpace(a.CoverImageAlt) ? "Describe the cover picture in its alt text." : "The cover picture is described."));

        var sentences = Math.Max(1, Sentence.Matches(plainBody + " ").Count);
        var perSentence = words / (double)sentences;
        checks.Add(new Check("Easy to read", perSentence <= 22,
            $"About {perSentence:0} words per sentence. Under 22 keeps it easy to read on a phone."));

        var slugWords = KeywordText.Words(Plain(kw)).Where(w => w.All(ch => ch < 128)).ToList();
        if (slugWords.Count > 0)
        {
            var inSlug = slugWords.All(w => a.Slug.Split('-').Contains(w));
            checks.Add(new Check("Keyword in the address", inSlug,
                inSlug ? "The address (slug) carries the keyword." : $"An address like \"{string.Join('-', slugWords)}\" helps; it can only be chosen when the article is first saved."));
        }
        return checks;
    }

    public static string Report(Article a, string keyword, List<Check> checks, string? demand)
    {
        var passed = checks.Count(c => c.Pass);
        var sb = new StringBuilder();
        sb.AppendLine($"SEO check of \"{a.Title}\" for \"{keyword}\": {passed} of {checks.Count} pass.");
        if (!string.IsNullOrWhiteSpace(demand)) sb.AppendLine(demand);
        foreach (var c in checks.Where(c => !c.Pass)) sb.AppendLine($"✗ {c.Name}: {c.Advice}");
        foreach (var c in checks.Where(c => c.Pass)) sb.AppendLine($"✓ {c.Name}: {c.Advice}");
        sb.Append("These are guides, not rules: keep the article accurate and readable first.");
        return sb.ToString();
    }
}
