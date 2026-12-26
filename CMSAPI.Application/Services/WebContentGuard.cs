using System.Text.RegularExpressions;

namespace CMSAPI.Application.Services;

/// <summary>
/// The content check for anything the CMS puts on nexeagle.com or Doctor Dekho without a person reading it first: page
/// text applied in Manage Website (script 65) and pull requests (script 64). It looks only at what a change adds, so text
/// already live is not judged again. Any problem stops the change.
///   * NMC: no promise or cure words, no "best"/"top" doctors or hospitals, no claim of being number one.
///   * Prices: Doctor Dekho is free for life for doctors; 1HMS is up to ₹12,000 a year and never "free".
///   * Partners: a hospital, centre or doctor is named only with consent on file (Content Playbook, script 61).
/// </summary>
public static class WebContentGuard
{
    private static readonly Regex Nmc = new(
        @"\b(guarantee[ds]?|no\.?\s?1\b|number\s?one|best\s+(doctors?|hospitals?|surgeons?|clinics?|treatments?|urologists?|specialists?)|top\s+(doctors?|hospitals?|surgeons?|urologists?|specialists?)|miracles?|cure[ds]?\b|100\s?%\s?(cure|success|safe|results?|recovery)|zero\s+(risk|side[- ]effects?)|painless\s+guarantee)" +
        @"|(गारंटी|सबसे\s+अच्छे?\s+(डॉक्टर|अस्पताल)|नंबर\s?(1|एक|वन))",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex HmsFree = new(@"1\s?HMS[^.\n]{0,80}\bfree\b|\bfree\b[^.\n]{0,40}1\s?HMS", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex HmsPrice = new(@"1\s?HMS[^\n]{0,120}?₹\s?([\d,]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex DdPaid = new(@"Doctor\s?Dekho[^.\n]{0,80}(₹\s?\d|\bper (month|year|annum)\b|\bsubscription\b|\bpaid plan\b)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static string Short(string s) => s.Length > 80 ? s[..80] + "…" : s;

    /// <summary>What is wrong with the added text, each beginning with where (a file or a field); empty when it may go live.</summary>
    public static List<string> Problems(string where, string added, IEnumerable<ContentGuardrails.Consent> consents, DateOnly today)
    {
        var problems = new List<string>();
        if (string.IsNullOrWhiteSpace(added)) return problems;
        if (Nmc.Match(added) is { Success: true } m) problems.Add($"{where}: take out \"{m.Value.Trim()}\" (NMC: no promises, cure words or claims of being the best).");
        if (HmsFree.Match(added) is { Success: true } f) problems.Add($"{where}: \"{Short(f.Value)}\": 1HMS is not free (up to ₹12,000 a year). Doctor Dekho is the free one.");
        foreach (Match p in HmsPrice.Matches(added))
            if (int.TryParse(p.Groups[1].Value.Replace(",", ""), out var rupees) && rupees > 12000)
                problems.Add($"{where}: \"{Short(p.Value)}\": 1HMS costs up to ₹12,000 a year.");
        if (DdPaid.Match(added) is { Success: true } d) problems.Add($"{where}: \"{Short(d.Value)}\": Doctor Dekho is free for life for doctors.");
        problems.AddRange(ContentGuardrails.ConsentProblems(added, consents, today).Select(c => where + ": " + c));
        return problems;
    }

    /// <summary>The lines of the new text that are not in the old one.</summary>
    public static string AddedLines(string? oldText, string newText)
    {
        var old = new HashSet<string>((oldText ?? "").Split('\n').Select(l => l.Trim()));
        return string.Join("\n", newText.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && !old.Contains(l)));
    }
}
