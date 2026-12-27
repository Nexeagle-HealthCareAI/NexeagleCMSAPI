using System.Text.RegularExpressions;

namespace CMSAPI.Application.Services;

/// <summary>
/// What hospitals and doctors ask and object to (MARKETING-35). A lead's message is kept when it is a question or an
/// objection about one of the topics below, in English, Hindi or Hinglish; one message can be about several topics.
/// Names, phone numbers, emails and links are taken out before it is stored, so examples can be shown and quoted.
/// </summary>
public static class LeadAskedRules
{
    public sealed record Topic(string Key, string Label, Regex Pattern);

    private static Regex R(string words) => new($@"(?<![\p{{L}}\p{{N}}])(?:{words})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>The topics, in the order they are shown.</summary>
    public static readonly IReadOnlyList<Topic> Topics = new List<Topic>
    {
        new("price", "Price and plans", R(@"price|pricing|cost|costs|charges?|fees?|rate|rates|kitna|kitne|kitni|paisa|paise|rupees?|rs\.?\s?\d|₹|expensive|costly|mehe?nga|mahe?nga|budget|discount|emi|subscription|plans?|per\s?month|per\s?year|monthly|yearly|annual|qeemat|कीमत|दाम|कितना|कितने|महंगा|पैसे|शुल्क")),
        new("abdm", "ABDM, ABHA and Ayushman", R(@"abdm|abha|ayushman|pm-?jay|nhcx|hfr|hpr|health\s?id|आयुष्मान|आभा")),
        new("migration", "Moving old data", R(@"migrat\w*|old\s+data|purana\s+data|purane\s+data|existing\s+data|previous\s+data|import\w*|excel|data\s+(?:transfer|shift|move)|पुराना\s+डेटा")),
        new("training", "Training and ease of use", R(@"train\w*|sikha\w*|sikhna|learn\w*|tutorial|how\s+to\s+use|kaise\s+(?:use|chala\w*|istemal)|easy\s+to\s+use|user\s?friendly|staff\s+ko|ट्रेनिंग|सिखा")),
        new("hardware", "Hardware and internet", R(@"printer|computer|laptop|tablet|mobile\s+app|android|iphone|scanner|barcode|hardware|internet|offline|wi-?fi|server|net\s+nahi|नेट|इंटरनेट|कंप्यूटर")),
        new("language", "Hindi and other languages", R(@"hindi|language|bhasha|regional|urdu|bengali|bangla|हिंदी|भाषा")),
        new("demo", "Demo, visit and call time", R(@"demo|demonstration|meeting|visit|call\s+(?:me|back|karo|kijiye|kare)|milna|mil\s+sakte|kab\s+(?:aa|mil|call)|available|time\s+slot|डेमो|मिलना|कॉल")),
        new("features", "What it can do", R(@"lab|laboratory|pharmacy|medical\s+store|billing|bill|invoice|gst|opd|ipd|\bot\b|operation\s+theatre|discharge|radiology|x-?ray|ct\s+scan|mri|pacs|dicom|report\w*|inventory|stock|appointment\w*|token|queue|prescription|reminder|whatsapp\s+(?:message|reminder)|insurance|tpa|bed|ward|बिलिंग|पर्ची|रिपोर्ट")),
        new("support", "Support and problems", R(@"support|help\s?line|problem|issue|error|bug|not\s+working|nahi\s+chal\w*|band\s+ho|login|password|otp|slow|crash\w*|समस्या|दिक्कत|चल\s+नहीं")),
        new("security", "Data safety and privacy", R(@"secure|security|privacy|private|data\s+(?:safe|security|leak|chori)|backup|cloud|hack\w*|confidential|सुरक्षित")),
        new("switching", "Already using another system", R(@"already\s+(?:using|have|use)|another\s+software|other\s+software|current\s+software|existing\s+software|competitor|pehle\s+se|pahle\s+se|abhi\s+(?:use|chal)\s+(?:kar|raha|rahe)|dusra\s+software|दूसरा\s+सॉफ्टवेयर|पहले\s+से")),
        new("trial", "Free trial and trying first", R(@"trial|try\s+(?:it|first|karna|kar)|test\s+(?:it|karna|kar)|free\s+(?:me|mein|hai|for)|muft|मुफ्त|फ्री|ट्रायल")),
        new("timing", "Not now or later", R(@"later|baad\s+me\w*|abhi\s+nahi|next\s+(?:month|week|year)|not\s+now|busy|no\s+time|not\s+interested|interest\s+nahi|zarurat\s+nahi|jarurat\s+nahi|need\s+nahi|बाद\s+में|अभी\s+नहीं|ज़रूरत\s+नहीं")),
        new("listing", "Doctor Dekho listing and profile", R(@"doctor\s?dekho|listing|listed|profile|verify|verified|verification|google\s+(?:par|pe|me|search)|online\s+(?:appointment|booking|patients?)|प्रोफाइल")),
        new("marketing", "Getting more patients (NexMarket)", R(@"nexmarket|crm|marketing|more\s+patients|patients?\s+(?:kaise|badha\w*|laa\w*)|leads?\b|advert\w*|promotion|social\s+media|seo|google\s+(?:ads|ranking|rank)|hoarding|banner|health\s+camp|मरीज़?\s+(?:बढ़ा|कैसे)|मार्केटिंग|प्रचार")),
        new("other", "Other questions", R(@"(?!)")),   // only by a question mark, see Classify
    };

    public static readonly IReadOnlyDictionary<string, string> Labels = Topics.ToDictionary(t => t.Key, t => t.Label);

    private static readonly Regex QuestionWords = R(@"how|what|which|when|where|why|who|can\s+(?:you|i|we|it)|could|does|do\s+you|is\s+(?:it|there)|are\s+there|will\s+(?:it|you)|kya|kaise|kaisa|kitna|kitne|kitni|kab|kaun|kahan|kyun|kyon|batao|bataiye|bataye|bataen|chahiye|need|want|please\s+(?:share|send|tell)|details?|info|jankari|जानकारी|क्या|कैसे|कब|कौन|कहाँ|क्यों|बताइए|बताओ|चाहिए");
    private static readonly Regex Objection = R(@"expensive|costly|mehe?nga|mahe?nga|not\s+interested|interest\s+nahi|zarurat\s+nahi|jarurat\s+nahi|no\s+need|already\s+(?:using|have)|pehle\s+se|later|baad\s+me\w*|abhi\s+nahi|not\s+now|problem|issue|not\s+working|nahi\s+chal\w*|महंगा|बाद\s+में|अभी\s+नहीं|ज़रूरत\s+नहीं|दिक्कत|समस्या");
    private static readonly Regex Greeting = new(@"^\s*(?:hi+|hello+|hey|hii+|namaste|namaskar|good\s+(?:morning|evening|afternoon|night)|ok+|okay|thanks?|thank\s+you|ty|yes|no|haan|ha|nahi|ji|👍|🙏|join)\W*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex Url = new(@"https?://\S+|www\.\S+", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Email = new(@"[\w.+-]+@[\w-]+\.[\w.-]+", RegexOptions.Compiled);
    private static readonly Regex Digits = new(@"\+?\d[\d\s-]{5,}\d", RegexOptions.Compiled);
    private static readonly Regex Spaces = new(@"\s{2,}", RegexOptions.Compiled);
    /// <summary>Words that are part of most hospital names; never removed from a message as if they were a name.</summary>
    private static readonly HashSet<string> CommonWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "hospital", "clinic", "nursing", "home", "care", "centre", "center", "health", "medical", "diagnostic", "diagnostics", "the", "and", "of",
        "dr", "doctor", "pvt", "ltd", "private", "limited", "multi", "super", "speciality", "specialty", "lab", "pharmacy", "city", "new", "and",
    };

    /// <summary>The topics a message is about, or none when it is not a question or an objection.</summary>
    public static IReadOnlyList<string> Classify(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return Array.Empty<string>();
        var t = text.Trim();
        if (t.Length < 8 || Greeting.IsMatch(t)) return Array.Empty<string>();
        var asks = t.Contains('?') || t.Contains('？') || QuestionWords.IsMatch(t) || Objection.IsMatch(t);
        if (!asks) return Array.Empty<string>();
        var found = Topics.Where(x => x.Key != "other" && x.Pattern.IsMatch(t)).Select(x => x.Key).ToList();
        if (found.Count == 0 && (t.Contains('?') || t.Contains('？'))) found.Add("other");
        return found;
    }

    /// <summary>The message with links, emails, phone numbers and the lead's own names taken out, one line, at most 400 characters.</summary>
    public static string Clean(string text, params string?[] names)
    {
        var t = Url.Replace(text, " ");
        t = Email.Replace(t, " ");
        t = Digits.Replace(t, " ");
        foreach (var word in names.Where(n => !string.IsNullOrWhiteSpace(n)).SelectMany(n => n!.Split(new[] { ' ', ',', '.', '-', '&', '(', ')' }, StringSplitOptions.RemoveEmptyEntries))
                     .Where(w => w.Length >= 3 && !CommonWords.Contains(w)).Distinct(StringComparer.OrdinalIgnoreCase))
            t = Regex.Replace(t, $@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(word)}(?![\p{{L}}\p{{N}}])", " ", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        t = Spaces.Replace(t.Replace('\n', ' ').Replace('\r', ' ').Replace('\t', ' '), " ").Trim(' ', ',', '.', '-', ':');
        return t.Length <= 400 ? t : t[..399].TrimEnd() + "…";
    }
}
