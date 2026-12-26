using System.Text.RegularExpressions;

namespace CMSAPI.Application.Services;

/// <summary>
/// The Content Playbook's guardrails (script 61), checked on every Content Planner piece and NexEagle Brand Studio
/// answer before approval: a partner named without consent on file, patient details, outcome or accuracy claims stated
/// as fact, promise words, and demo footage without a test-patient label. Must problems stop approval; should problems
/// are for the writer to look at.
/// </summary>
public static class ContentGuardrails
{
    public sealed record Consent(string Name, IReadOnlyList<string> OtherNames, string Status, string Covers, DateOnly? Until);

    public sealed class Result
    {
        public List<string> Must { get; } = new();
        public List<string> Should { get; } = new();
        public bool Ok => Must.Count == 0;
    }

    public static readonly string[] Kinds = { "hospital", "centre", "doctor", "person" };
    public static readonly string[] Statuses = { "asked", "agreed", "refused", "withdrawn" };
    public static readonly string[] CoverItems = { "name", "logo", "photos", "video", "quote", "numbers" };

    private static readonly Regex Phone = new(@"(\+?91[\s-]?)?\b[6-9]\d{4}[\s-]?\d{5}\b", RegexOptions.Compiled);
    private static readonly Regex PatientIds = new(@"\b(UHID|MRN|IPD\s?no\.?|OPD\s?no\.?|bed\s?no\.?|patient\s?(name|id)|reg(istration)?\s?no\.?)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Promise = new(@"\b(guarantee[ds]?|100\s?%|no\.?\s?1\b|number\s?one|best in (india|bihar|the country)|zero errors?|error[- ]free|cure[ds]?|miracle)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Claim = new(@"\b\d{1,3}(\.\d+)?\s?%\s?(more|less|fewer|faster|better|accura\w*|reduction|increase|decrease|of errors|saving)|\b(accuracy|accurate) (of|rate|is)\b|\b\d+x (faster|more|better)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Opinion = new(@"\b(in my opinion|i think|i believe|from (the|our|my) (initial|early) data|we measured|we saw|measured)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Demo = new(@"\b(demo|screen recording|screen-recording|walkthrough|vita (demo|in action))\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex TestLabel = new(@"\b(test (patient|data)|example data|dummy data|sample patient)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static bool Names(string text, string name) =>
        name.Trim().Length >= 3 && Regex.IsMatch(text, $@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(name.Trim())}(?![\p{{L}}\p{{N}}])", RegexOptions.IgnoreCase);

    /// <summary>Partners named in the text without consent on file that covers it (also used for website pull requests).</summary>
    public static List<string> ConsentProblems(string text, IEnumerable<Consent> consents, DateOnly today, bool video = false)
    {
        var problems = new List<string>();
        foreach (var c in consents)
        {
            var named = Names(text, c.Name) || c.OtherNames.Any(o => Names(text, o));
            if (!named) continue;
            var covers = c.Covers.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (c.Status != "agreed") problems.Add($"\"{c.Name}\" is named, but their consent is {(c.Status == "asked" ? "not given yet" : c.Status)}: take the name out or get it in writing first.");
            else if (c.Until is { } u && u < today) problems.Add($"\"{c.Name}\" agreed only until {u:d MMM yyyy}: ask again before naming them.");
            else if (!covers.Contains("name", StringComparer.OrdinalIgnoreCase)) problems.Add($"\"{c.Name}\" agreed to {string.Join(", ", covers)}, not to being named.");
            else if (video && !covers.Contains("video", StringComparer.OrdinalIgnoreCase)) problems.Add($"\"{c.Name}\" agreed to {string.Join(", ", covers)}, not to being in a video.");
        }
        return problems;
    }

    public static Result Check(string? text, IEnumerable<Consent> consents, DateOnly today, string? recordingNote = null, bool video = false)
    {
        var r = new Result();
        var t = text ?? string.Empty;
        r.Must.AddRange(ConsentProblems(t, consents, today, video));
        if (Phone.Match(t) is { Success: true } p) r.Must.Add($"Take out \"{p.Value}\": no phone numbers of patients or staff in posts.");
        if (PatientIds.Match(t) is { Success: true } id) r.Must.Add($"Take out \"{id.Value}\": no patient details, IDs or records in posts.");
        if (Promise.Match(t) is { Success: true } m) r.Must.Add($"Take out \"{m.Value.Trim()}\": no promises, cure words or claims of being number one.");
        if (Claim.Match(t) is { Success: true } cl && !Opinion.IsMatch(t))
            r.Should.Add($"\"{cl.Value.Trim()}\" reads as a measured result: give the measurement and its source, or say it is your view (\"in my opinion\").");
        if ((Demo.IsMatch(t) || Demo.IsMatch(recordingNote ?? string.Empty)) && !TestLabel.IsMatch(t + " " + recordingNote))
            r.Should.Add("A demo or screen recording: show \"Test patient\" on screen and say it is test data.");
        return r;
    }
}
