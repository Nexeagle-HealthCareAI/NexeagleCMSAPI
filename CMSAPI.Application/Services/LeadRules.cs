using System.Text.RegularExpressions;

namespace CMSAPI.Application.Services;

/// <summary>
/// Where a hospital or doctor lead came from, and who is writing on a chat (script 68). Channel keys are
/// "area.way" (whatsapp.ad, website.search …); <see cref="Label"/> gives the words shown on screen.
/// </summary>
public static class LeadRules
{
    /// <summary>Days with no contact before a lead in Enquiry or Talking is flagged Gone quiet.</summary>
    public const int GoneQuietDays = 14;

    /// <summary>A reply this many days after a broadcast message to the same number counts as a broadcast reply.</summary>
    public const int BroadcastReplyDays = 7;

    public static readonly (string Key, string Label)[] Channels =
    {
        ("whatsapp.ad", "WhatsApp · click-to-WhatsApp ad"),
        ("whatsapp.drive", "WhatsApp · drive link"),
        ("whatsapp.broadcast", "WhatsApp · broadcast reply"),
        ("whatsapp.direct", "WhatsApp · direct"),
        ("instagram.dm", "Instagram · message"),
        ("instagram.comment", "Instagram · comment"),
        ("instagram.form", "Instagram · lead form"),
        ("facebook.dm", "Facebook · message"),
        ("facebook.comment", "Facebook · comment"),
        ("facebook.form", "Facebook · lead form"),
        ("website.ads", "Website · Google Ads"),
        ("website.search", "Website · search"),
        ("website.ai", "Website · AI assistant"),
        ("website.social", "Website · from social media"),
        ("website.referral", "Website · another site"),
        ("website.direct", "Website · direct"),
        ("google.form", "Google · lead form"),
        ("field.call", "Field · call"),
        ("field.visit", "Field · visit"),
        ("field.event", "Field · event"),
        ("field.partner", "Field · partner"),
        ("field.referral", "Field · referral"),
        ("field.manual", "Field · added by hand"),
        ("other", "Other"),
    };

    public static string Label(string? channel) =>
        Channels.FirstOrDefault(c => c.Key == channel).Label ?? (string.IsNullOrWhiteSpace(channel) ? "Unknown" : channel);

    public static bool IsChannel(string? channel) => Channels.Any(c => c.Key == channel);

    private static readonly string[] AiHosts = { "chatgpt.com", "chat.openai.com", "perplexity.ai", "gemini.google.com", "copilot.microsoft.com", "claude.ai", "meta.ai", "you.com" };
    private static readonly string[] SearchHosts = { "google.", "bing.com", "duckduckgo.com", "yahoo.", "yandex.", "ecosia.org" };
    private static readonly string[] SocialHosts = { "facebook.com", "instagram.com", "l.facebook.com", "lm.facebook.com", "linkedin.com", "youtube.com", "t.co", "x.com", "twitter.com", "whatsapp.com" };

    /// <summary>A website form's channel from its UTM tags, click ids and referrer.</summary>
    public static string WebsiteChannel(string? utmSource, string? utmMedium, string? referrer, bool hasGoogleClick = false)
    {
        var src = (utmSource ?? string.Empty).Trim().ToLowerInvariant();
        var med = (utmMedium ?? string.Empty).Trim().ToLowerInvariant();
        if (hasGoogleClick || med is "cpc" or "ppc" or "paid" or "paidsearch" && src is "google" or "" or "adwords") return "website.ads";
        if (AiHosts.Any(h => src.Contains(h)) || src is "chatgpt" or "perplexity" or "gemini" or "copilot" or "claude") return "website.ai";
        if (src is "facebook" or "instagram" or "fb" or "ig" or "linkedin" or "youtube" or "whatsapp" || med is "social") return "website.social";
        var host = Host(referrer);
        if (host != null)
        {
            if (AiHosts.Any(h => host.EndsWith(h, StringComparison.Ordinal))) return "website.ai";
            if (SearchHosts.Any(h => host.Contains(h, StringComparison.Ordinal))) return "website.search";
            if (SocialHosts.Any(h => host.EndsWith(h, StringComparison.Ordinal))) return "website.social";
            if (!host.EndsWith("nexeagle.com", StringComparison.Ordinal)) return "website.referral";
        }
        if (src is "google" or "bing" || med is "organic") return "website.search";
        return src.Length > 0 ? "website.referral" : "website.direct";
    }

    private static string? Host(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        return Uri.TryCreate(url.Trim(), UriKind.Absolute, out var u) ? u.Host.ToLowerInvariant() : null;
    }

    /// <summary>The channel a lead was made from, read from its own Source and UTM fields (when no touch says better).</summary>
    public static string ChannelFromLead(string? source, string? utmSource, string? utmMedium, string? utmCampaign)
    {
        var s = (source ?? string.Empty).Trim().ToLowerInvariant();
        var us = (utmSource ?? string.Empty).Trim().ToLowerInvariant();
        if (utmCampaign == DriveRules.Campaign && s == "whatsapp") return "whatsapp.drive";
        return s switch
        {
            "whatsapp" => "whatsapp.direct",
            "website" or "web" or "website form" => WebsiteChannel(utmSource, utmMedium, null),
            "google" or "google ads" or "google lead form" => "google.form",
            "facebook" => us.Contains("instagram") ? "instagram.form" : "facebook.form",
            "instagram" => "instagram.form",
            "cold call" or "call" => "field.call",
            "visit" or "field" => "field.visit",
            "event" => "field.event",
            "partner" => "field.partner",
            "referral" => "field.referral",
            "manual" or "added by hand" or "crm" => "field.manual",
            _ => "other",
        };
    }

    // ── Who is writing ──────────────────────────────────────────────────────

    private static readonly Regex HospitalWords = new(
        @"\b(hospital|hospitals|clinic|clinics|nursing\s*home|beds?|bedded|1\s?hms|1\s?rad|hms|software|billing|opd\s*software|demo|subscription|listing|list\s+my|register\s+my|my\s+clinic|my\s+hospital|diagnostic|lab\s+software|pathology|radiology|pacs|abdm|abha|nabh|reception|front\s*desk|join|nexmarket|crm|marketing\s+software|more\s+patients)\b" +
        @"|अस्पताल|क्लिनिक|नर्सिंग|सॉफ्टवेयर|बेड",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex PatientWords = new(
        @"\b(appointment|book\s+(a\s+)?doctor|dard|pain|fever|bukhar|khansi|cough|dikhana|dikhane|ilaaj|ilaj|treatment|operation|report\s+(aaya|dikhana)|sugar|bp|pregnan\w*|bachcha|bacche|mera\s+beta|meri\s+beti|kab\s+baithte|kab\s+milenge|available\s+today|fees?\s+kitni)\b" +
        @"|दर्द|बुखार|इलाज|डॉक्टर\s+साहब",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>
    /// A guess at who is writing from the first messages: "hospital" (a hospital, clinic, centre or doctor), "patient",
    /// or null when the words don't say. Only a guess: a person confirms it with one tap.
    /// </summary>
    public static string? SuggestWho(IEnumerable<string?> texts)
    {
        var text = string.Join("\n", texts.Where(t => !string.IsNullOrWhiteSpace(t)));
        if (text.Length == 0) return null;
        var h = HospitalWords.Matches(text).Count;
        var p = PatientWords.Matches(text).Count;
        if (h > 0 && h >= p) return "hospital";
        if (p > 0) return "patient";
        return null;
    }

    public static readonly string[] WhoValues = { "patient", "hospital", "other" };

    public static string WhoLabel(string? who) => who switch
    {
        "patient" => "Patient",
        "hospital" => "Hospital or doctor",
        "other" => "Other",
        _ => "Not sorted",
    };

    public static readonly string[] Kinds = { "hospital", "clinic", "diagnostic", "doctor" };
    public static readonly string[] ProductNames = { "1HMS", "1Rad", "Doctor Dekho", "NexMarket" };

    /// <summary>The last 10 digits of a phone number, for matching one person across channels.</summary>
    public static string? PhoneKey(string? phone)
    {
        if (string.IsNullOrWhiteSpace(phone)) return null;
        var digits = new string(phone.Where(char.IsDigit).ToArray());
        return digits.Length >= 10 ? digits[^10..] : null;
    }

    /// <summary>A line short enough for a timeline row.</summary>
    public static string? Short(string? text, int max = 160)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var t = Regex.Replace(text.Trim(), @"\s+", " ");
        return t.Length <= max ? t : t[..(max - 1)] + "…";
    }
}
