using System.Text.RegularExpressions;

namespace CMSAPI.Application.Services;

/// <summary>
/// Google review replies, with no database. Reads a review (its language, what it praises, whether it needs a person)
/// and writes a reply that sounds like the reviewer: Hindi for Hindi, Hinglish for Hinglish, English otherwise, short
/// for a short review, simple words, their first name, and the things they liked. Only praise of 4 or 5 stars may be
/// posted on its own; low ratings, complaints, questions and anything about an illness, a treatment, a bill or a price
/// get a draft that waits for a person, because a public reply must never confirm someone was a patient or discuss it.
/// </summary>
public static class ReviewRules
{
    public enum Kind { Praise, LowRating, Complaint, Health, Money, Question, Emergency, OtherScript }

    public sealed record Reading(string Language, Kind Kind, string? Reason, bool Urgent, List<string> Topics, string Text);

    private static Regex R(string pattern) => new(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex Devanagari = new(@"\p{IsDevanagari}", RegexOptions.Compiled);
    private static readonly Regex OtherScripts = new(@"[\p{IsBengali}\p{IsArabic}\p{IsGurmukhi}\p{IsTamil}\p{IsTelugu}]", RegexOptions.Compiled);
    private static readonly Regex HinglishWords = R(@"\b(hai|hain|bahut|bohot|bhut|accha|acha|achha|achchha|badhiya|bdhiya|bariya|sahi|bhi|nahi|nhi|mein|mai|ke|ki|ka|ko|se|aur|sab|log|bhai|ji|sahab|saheb|dhanyavad|dhanyawad|shukriya|ilaj|ilaaj|thik|theek|jaldi|aap|aapka|hamara|mera|meri|kiya|kar|raha|rahi|tha|thi|wala|wale)\b");

    private static readonly Regex Emergency = R(@"\b(died|death|dead|passed away|expired|maut|mar gay[ae]|mrityu|negligence|laparwahi|lapparwahi)\b|मौत|मृत्यु|लापरवाही");
    private static readonly Regex Complaint = R(@"\b(bad|worst|poor|rude|dirty|late|delay(ed)?|waited|waiting|wait|unhelpful|unprofessional|careless|never|refund|cheat(ed|ing)?|fraud|scam|problem|issue|disappoint(ed|ing)?|not good|not happy|no response|kharab|bekar|bakwas|ganda|gandagi|der|intezaar|intezar|pareshan|pareshani|dhoka|badtameez|lootna|loot)\b|खराब|बेकार|बकवास|गंदा|देर|परेशान|धोखा|लूट");
    private static readonly Regex Health = R(@"\b(surgery|operation|operated|treatment|treated|ilaj|ilaaj|pain|dard|cancer|stone|pathri|kidney|pregnan\w*|delivery|c-section|report|reports|test|tests|medicine|medicines|dawai|dawa|tablet|injection|disease|bimari|bemari|diagnos\w*|admit\w*|bharti|icu|fever|bukhar|sugar|diabetes|bp|blood|xray|x-ray|mri|ct scan|ultrasound|scan|therapy|recover\w*|cured?|patient|mareez|mariz)\b|इलाज|ऑपरेशन|दर्द|दवा|बीमारी|रिपोर्ट|जांच|मरीज़|मरीज|भर्ती|बुखार");
    private static readonly Regex Money = R(@"\b(price|prices|fee|fees|charge[ds]?|cost|costly|expensive|cheap|mehnga|mahenga|paisa|paise|rupees?|rs\.?|bill|billing|payment|discount)\b|₹|पैसा|पैसे|महंगा|बिल|फीस");

    private static readonly (string Key, Regex Words)[] TopicWords =
    {
        ("staff", R(@"\b(staff|team|behaviour|behavior|polite|friendly|helpful|caring|cooperative|co-operative|vyavhar|vyavahar|vyavhaar|vyawhar|nurse|nurses|reception)\b|स्टाफ|व्यवहार")),
        ("doctor", R(@"\b(doctor|doctors|dr|daktar|sahab|physician|consultant)\b|डॉक्टर|डाक्टर")),
        ("quick", R(@"\b(quick|quickly|fast|on time|in time|prompt|jaldi|turant|speedy)\b|जल्दी|तुरंत")),
        ("easy", R(@"\b(easy|easily|simple|smooth|convenient|aasan|asaan|aasaan|user friendly|user-friendly)\b|आसान")),
        ("booking", R(@"\b(book|booking|booked|appointment|appointments)\b|बुकिंग|अपॉइंटमेंट")),
        ("clean", R(@"\b(clean|cleanliness|hygiene|hygienic|neat|saaf|safai|saaf-safai)\b|साफ")),
        ("support", R(@"\b(support|response|responsive|service|guidance|guide|help|madad)\b|मदद|सेवा")),
        ("software", R(@"\b(software|system|hms|app|application|platform|website|portal)\b|सॉफ्टवेयर")),
    };

    /// <summary>Google adds a translation above the original; read the reviewer's own words.</summary>
    public static string Original(string? comment)
    {
        var t = (comment ?? string.Empty).Trim();
        var i = t.IndexOf("(Original)", StringComparison.Ordinal);
        if (i >= 0) t = t[(i + "(Original)".Length)..].Trim();
        else if (t.StartsWith("(Translated by Google)", StringComparison.Ordinal))
            t = t["(Translated by Google)".Length..].Trim();
        return t;
    }

    public static string LanguageOf(string text)
    {
        if (Devanagari.IsMatch(text)) return "hi";
        if (OtherScripts.IsMatch(text)) return "other";
        return HinglishWords.Matches(text).Count >= 2 ? "hinglish" : "en";
    }

    public static Reading Read(int stars, string? comment)
    {
        var text = Original(comment);
        var lang = LanguageOf(text);
        var topics = TopicWords.Where(t => t.Words.IsMatch(text)).Select(t => t.Key).ToList();
        // "Service" and "help" are in most reviews; name them only when nothing more telling was praised.
        if (topics.Count > 1) topics.Remove("support");
        if (topics.Contains("booking")) topics.Remove("easy");      // "booking was easy" reads as "booking simple"
        topics = topics.Take(2).ToList();

        if (Emergency.Match(text) is { Success: true } e) return new(lang, Kind.Emergency, $"Mentions \"{e.Value}\": a person must answer, carefully.", true, topics, text);
        if (stars is > 0 and <= 3) return new(lang, Kind.LowRating, $"{stars}-star review.", stars <= 2, topics, text);
        if (Complaint.Match(text) is { Success: true } c) return new(lang, Kind.Complaint, $"Sounds like a complaint (\"{c.Value}\").", false, topics, text);
        if (Health.Match(text) is { Success: true } h) return new(lang, Kind.Health, $"Mentions \"{h.Value}\": the reply must not talk about their health or treatment.", false, topics, text);
        if (Money.Match(text) is { Success: true } m) return new(lang, Kind.Money, $"Mentions \"{m.Value}\": money questions get a person.", false, topics, text);
        if (text.Contains('?')) return new(lang, Kind.Question, "Asks something.", false, topics, text);
        if (lang == "other") return new(lang, Kind.OtherScript, "Written in a language the replies don't cover yet.", false, topics, text);
        return new(lang, Kind.Praise, null, false, topics, text);
    }

    /// <summary>The reviewer's first name as they show it on Google, or null (anonymous, a number, or no letters).</summary>
    public static string? FirstName(string? displayName, bool anonymous)
    {
        if (anonymous || string.IsNullOrWhiteSpace(displayName)) return null;
        var first = displayName.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries)[0].Trim('.', ',', '-', '_');
        if (first.Equals("A", StringComparison.OrdinalIgnoreCase) || first.Length < 2 || first.Length > 20 || !first.All(ch => char.IsLetter(ch) || char.GetUnicodeCategory(ch) is System.Globalization.UnicodeCategory.NonSpacingMark or System.Globalization.UnicodeCategory.SpacingCombiningMark))
            return null;
        return Devanagari.IsMatch(first) ? first : char.ToUpperInvariant(first[0]) + first[1..].ToLowerInvariant();
    }

    // Hindi and Hinglish in the oblique form ("… ke baare mein"), so no word has to agree with a gender.
    private static readonly Dictionary<string, (string En, string Hl, string Hi)> TopicText = new()
    {
        ["staff"] = ("the team helpful", "team ke vyavhar", "टीम के व्यवहार"),
        ["doctor"] = ("the doctor kind", "doctor ke vyavhar", "डॉक्टर के व्यवहार"),
        ["staff+doctor"] = ("the doctor and the team kind", "doctor aur team ke vyavhar", "डॉक्टर और टीम के व्यवहार"),
        ["quick"] = ("things quick", "jaldi kaam", "जल्दी काम"),
        ["easy"] = ("it easy to use", "aasaan tareeke", "आसान तरीके"),
        ["booking"] = ("booking simple", "aasaan booking", "आसान बुकिंग"),
        ["clean"] = ("the place clean", "saaf-safai", "साफ़-सफ़ाई"),
        ["support"] = ("the support helpful", "hamari madad", "हमारी मदद"),
        ["software"] = ("the software useful", "hamare software", "हमारे सॉफ्टवेयर"),
    };

    private static List<string> Merge(List<string> topics) =>
        topics.Contains("staff") && topics.Contains("doctor") ? new() { "staff+doctor" } : topics;

    private static string Pick(string seed, params string[] options)
    {
        var h = 0;
        foreach (var ch in seed) h = unchecked(h * 31 + ch);
        return options[(h & 0x7fffffff) % options.Length];
    }

    private static string Cap(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    private static string Join(IReadOnlyList<string> parts, string and) =>
        parts.Count switch { 0 => string.Empty, 1 => parts[0], _ => $"{parts[0]} {and} {parts[1]}" };

    /// <summary>A thank-you in the reviewer's language and length, for praise. seed keeps one review's wording stable.</summary>
    public static string Thanks(Reading r, string? name, string signOff, string seed)
    {
        var shortOne = r.Text.Length < 40;
        var lines = new List<string>();
        switch (r.Language)
        {
            case "hi":
                lines.Add(r.Text.Length == 0
                    ? (name == null ? "रेटिंग के लिए बहुत धन्यवाद!" : $"रेटिंग के लिए बहुत धन्यवाद, {name} जी!")
                    : name == null ? Pick(seed, "बहुत धन्यवाद!", "दिल से शुक्रिया!") : Pick(seed, $"बहुत धन्यवाद, {name} जी!", $"दिल से शुक्रिया, {name} जी!"));
                if (r.Text.Length > 0)
                    lines.Add(r.Topics.Count == 0 ? "खुशी है कि आपका अनुभव अच्छा रहा।"
                        : $"{Join(Merge(r.Topics).Select(t => TopicText[t].Hi).ToList(), "और")} के बारे में आपके शब्द पढ़कर खुशी हुई।");
                if (!shortOne) lines.Add(Pick(seed + "c", "हम हमेशा आपकी मदद के लिए हैं।", "आपका भरोसा हमारे लिए बहुत मायने रखता है।"));
                break;
            case "hinglish":
                lines.Add(r.Text.Length == 0
                    ? (name == null ? "Rating ke liye bahut shukriya!" : $"Rating ke liye bahut shukriya, {name} ji!")
                    : name == null ? Pick(seed, "Bahut shukriya!", "Dil se shukriya!") : Pick(seed, $"Bahut shukriya, {name} ji!", $"Dil se shukriya, {name} ji!"));
                if (r.Text.Length > 0)
                    lines.Add(r.Topics.Count == 0 ? "Khushi hui ki aapka anubhav accha raha."
                        : Cap($"{Join(Merge(r.Topics).Select(t => TopicText[t].Hl).ToList(), "aur")} ke baare mein aapke shabd padh kar khushi hui."));
                if (!shortOne) lines.Add(Pick(seed + "c", "Hum hamesha aapki madad ke liye hain.", "Aapka bharosa hamare liye bahut maayne rakhta hai."));
                break;
            default:
                lines.Add(r.Text.Length == 0
                    ? (name == null ? "Thank you for the rating!" : $"Thank you for the rating, {name}!")
                    : name == null ? Pick(seed, "Thank you!", "Thanks a lot!") : Pick(seed, $"Thank you, {name}!", $"Thanks a lot, {name}!"));
                if (r.Text.Length > 0)
                    lines.Add(r.Topics.Count == 0 ? "We're glad you had a good experience."
                        : $"We're glad you found {Join(Merge(r.Topics).Select(t => TopicText[t].En).ToList(), "and")}.");
                if (!shortOne) lines.Add(Pick(seed + "c", "We're always here to help.", "Your kind words mean a lot to the whole team."));
                break;
        }
        return string.Join(" ", lines) + (string.IsNullOrWhiteSpace(signOff) ? string.Empty : "\n– " + signOff.Trim());
    }

    /// <summary>A draft for a person to check: sorry and a way to talk privately, or thanks without touching on health or money.</summary>
    public static string Draft(Reading r, string? name, string signOff, string? phone, string? email, string seed)
    {
        if (r.Kind is Kind.Health or Kind.Money or Kind.Question)
        {
            // Thanks, with nothing about their care, and a private way to ask anything.
            var thanks = Thanks(r with { Topics = r.Topics.Where(t => t is not ("doctor" or "clean")).ToList() }, name, string.Empty, seed);
            var contact = Contact(r.Language, phone, email, sorry: false);
            return thanks + (contact.Length > 0 ? " " + contact : string.Empty) + Sign(signOff);
        }
        var who = r.Language switch
        {
            "hi" => name == null ? "" : $"{name} जी, ",
            "hinglish" => name == null ? "" : $"{name} ji, ",
            _ => name == null ? "" : $"{name}, ",
        };
        var sorry = r.Language switch
        {
            "hi" => who + "हमें अफ़सोस है कि आपका अनुभव अच्छा नहीं रहा।",
            "hinglish" => who + "hamein afsos hai ki aapka anubhav accha nahi raha.",
            _ => (name == null ? "We're" : who + "we're") + " sorry your experience was not good.",
        };
        if (r.Language != "en" || name == null) sorry = char.ToUpperInvariant(sorry[0]) + sorry[1..];
        return sorry + " " + Contact(r.Language, phone, email, sorry: true) + Sign(signOff);
    }

    private static string Sign(string signOff) => string.IsNullOrWhiteSpace(signOff) ? string.Empty : "\n– " + signOff.Trim();

    private static string Contact(string language, string? phone, string? email, bool sorry)
    {
        var how = phone != null ? phone : email;
        return (language, how, sorry) switch
        {
            ("hi", null, true) => "कृपया हमसे संपर्क करें, ताकि हम समझकर इसे ठीक कर सकें।",
            ("hi", _, true) => $"कृपया हमें {how} पर संपर्क करें, ताकि हम समझकर इसे ठीक कर सकें।",
            ("hi", null, false) => string.Empty,
            ("hi", _, false) => $"कोई भी सवाल हो तो {how} पर संपर्क करें।",
            ("hinglish", null, true) => "Kripya humse baat karein, taaki hum samajh kar ise theek kar sakein.",
            ("hinglish", _, true) => $"Kripya humein {how} par sampark karein, taaki hum samajh kar ise theek kar sakein.",
            ("hinglish", null, false) => string.Empty,
            ("hinglish", _, false) => $"Koi bhi sawal ho to {how} par sampark karein.",
            (_, null, true) => "Please get in touch with us so we can understand and set it right.",
            (_, _, true) => $"Please contact us on {how} so we can understand and set it right.",
            (_, null, false) => string.Empty,
            _ => $"For any questions, please contact us on {how}.",
        };
    }

    // ── checks on any reply before it goes on Google ──────────────────────────

    private static readonly Regex Promise = R(@"\b(guarantee[ds]?|permanent(ly)? cure|cured|100\s?%|no side effects?|best (doctor|hospital) in|cheapest|number\s?1|no\.\s?1)\b");
    private static readonly Regex HealthInReply = R(@"\b(surgery|operation|treatment|diagnos\w*|your (condition|illness|disease|report|reports)|medicine|dose|recovery|ilaj|bimari|dawai)\b|इलाज|बीमारी|दवा");

    public static (List<string> Must, List<string> Should) Check(string? reply)
    {
        var must = new List<string>();
        var should = new List<string>();
        var t = (reply ?? string.Empty).Trim();
        if (t.Length == 0) must.Add("Write the reply.");
        if (t.Length > 4000) must.Add("A reply can be at most 4,000 characters.");
        if (Promise.Match(t) is { Success: true } p) must.Add($"Remove \"{p.Value}\": no promises or claims in public.");
        if (HealthInReply.Match(t) is { Success: true } h) should.Add($"\"{h.Value}\": a public reply should not talk about anyone's health or treatment.");
        return (must, should);
    }

    /// <summary>Whether a review may be answered on its own, and if not why (for the log).</summary>
    public static string? WhyNotAuto(Reading r, int stars, int minStars, DateTime writtenAt, DateTime? onSince, DateTime now, int sentToday, int maxPerDay, bool hasReply)
    {
        if (hasReply) return "Already has a reply.";
        if (r.Kind != Kind.Praise) return r.Reason;
        if (stars < minStars) return $"{stars} stars is below the {minStars}-star setting.";
        if (onSince == null || writtenAt < onSince) return "Written before auto-replies were switched on.";
        if (writtenAt < now.AddDays(-14)) return "Older than 14 days.";
        if (sentToday >= maxPerDay) return "Today's limit of automatic replies is reached.";
        return null;
    }
}
