using System.Text.RegularExpressions;

namespace CMSAPI.Application.Services;

/// <summary>
/// The auto-reply rules for the WhatsApp marketing number, with no database: what an incoming message is about,
/// and what to do with it. The CMS only ever sends the texts the team wrote (welcome, timings, address, booking,
/// hand-over, emergency, follow-up), and only inside WhatsApp's 24-hour window. Anything medical, a price,
/// a complaint, an emergency, a photo or voice note, or a question no rule covers goes to a person.
/// When unsure, it hands over: a person replying late is better than a wrong automatic answer.
/// </summary>
public static class WaAuto
{
    public static readonly string[] Stages = { "New", "Talking", "Converted", "Closed" };

    /// <summary>The texts the team can set, in the order they are joined when one message asks two things.</summary>
    public static readonly string[] AnswerKinds = { "booking", "hours", "address" };

    /// <summary>Answers a person (or Claude) can send with one tap: the set texts.</summary>
    public static readonly string[] SendableKinds = { "welcome", "hours", "address", "booking", "followup" };

    /// <summary>A person replied this recently: the auto-replies stay quiet.</summary>
    public static readonly TimeSpan PersonTalking = TimeSpan.FromHours(2);

    /// <summary>The same automatic text is not sent twice to one person within this time.</summary>
    public static readonly TimeSpan NoRepeat = TimeSpan.FromHours(12);

    /// <summary>An incoming message older than this when the auto-replies first see it is not answered automatically.</summary>
    public static readonly TimeSpan TooLate = TimeSpan.FromMinutes(30);

    /// <summary>Someone who has not written for this long counts as new again (gets the welcome).</summary>
    public static readonly TimeSpan NewAgain = TimeSpan.FromDays(30);

    // Word lists: English, Hinglish (Hindi in Latin letters) and Hindi. Matched as whole words in lower case.
    private static readonly string[] Emergency =
    {
        "emergency", "urgent", "urgently", "ambulance", "accident", "unconscious", "behosh", "behos", "heart attack", "stroke",
        "critical", "icu", "saans nahi", "can't breathe", "cant breathe", "not breathing", "bleeding heavily", "suicide", "poison", "zeher", "jahar",
        "आपातकाल", "इमरजेंसी", "एम्बुलेंस", "बेहोश",
    };
    private static readonly string[] Medical =
    {
        "pain", "dard", "fever", "bukhar", "bukhaar", "cough", "khansi", "khasi", "cold", "vomit", "vomiting", "ulti", "bleeding", "khoon", "blood",
        "sugar", "bp", "pressure", "diabetes", "thyroid", "pregnant", "pregnancy", "period", "periods", "headache", "chest", "breath", "breathing",
        "saans", "infection", "rash", "itching", "khujli", "injury", "chot", "fracture", "medicine", "medicines", "dawa", "dawai", "dava", "tablet",
        "tablets", "capsule", "syrup", "dose", "injection", "report", "reports", "test", "scan", "x-ray", "xray", "mri", "ct", "ultrasound",
        "symptom", "symptoms", "treatment", "ilaj", "ilaaj", "disease", "bimari", "beemari", "operation", "surgery", "stone", "pathri",
        "cancer", "tumour", "tumor", "kidney", "liver", "heart", "dil", "loose motion", "diarrhoea", "diarrhea", "jaundice", "piliya",
        "allergy", "swelling", "sujan", "weakness", "kamzori", "dizzy", "chakkar", "side effect", "side effects", "baby", "bachcha", "bacche",
        "दर्द", "बुखार", "दवा", "दवाई", "खांसी", "उल्टी", "खून", "रिपोर्ट", "इलाज", "बीमारी", "ऑपरेशन", "पथरी", "गर्भ", "शुगर",
    };
    private static readonly string[] Complaint =
    {
        "complaint", "complain", "shikayat", "shikayaat", "worst", "rude", "refund", "cheat", "cheated", "fraud", "scam", "angry", "gussa",
        "disappointed", "not happy", "unhappy", "bad service", "bad experience", "wrong", "galat", "bekar", "bakwas", "legal", "consumer court",
        "never again", "waste of", "dhokha", "शिकायत", "धोखा", "गलत", "बेकार",
    };
    private static readonly string[] Price =
    {
        "price", "prices", "pricing", "cost", "costs", "fee", "fees", "charge", "charges", "charged", "rate", "rates", "rupee", "rupees", "rs",
        "inr", "discount", "offer", "package", "packages", "subscription", "quotation", "quote", "kitna paisa", "kitne paise", "kitne ka",
        "kitna lagega", "kitna lega", "kitna hoga", "kharcha", "kharch", "paisa", "paise", "budget", "emi", "insurance", "ayushman", "pmjay",
        "कीमत", "फीस", "पैसे", "पैसा", "खर्च", "चार्ज",
    };
    private static readonly string[] Hours =
    {
        "timing", "timings", "time table", "timetable", "opening", "closing", "open", "closed", "hours", "khula", "khulta", "khulega", "band",
        "kab", "kitne baje", "baje", "samay", "waqt", "opd", "sunday", "holiday", "chhutti", "chutti", "today open", "aaj", "समय", "कब",
        "खुला", "बजे",
    };
    private static readonly string[] Address =
    {
        "address", "location", "located", "where", "kahan", "kaha", "kidhar", "map", "maps", "direction", "directions", "route", "reach",
        "landmark", "branch", "pata kya", "pata bataye", "pata batao", "pata bata", "pin code", "pincode", "पता", "कहाँ", "कहां", "लोकेशन",
    };
    private static readonly string[] Booking =
    {
        "book", "booking", "appointment", "apointment", "appoinment", "appointmnt", "slot", "register", "registration", "demo", "sign up",
        "signup", "milna hai", "dikhana hai", "dikhana", "consult", "consultation", "token", "number lagana", "बुक", "अपॉइंटमेंट", "दिखाना",
    };
    private static readonly string[] Greeting =
    {
        "hi", "hii", "hiii", "hello", "helo", "hey", "namaste", "namaskar", "salam", "salaam", "assalamualaikum", "assalam", "aslam",
        "good morning", "good afternoon", "good evening", "gm", "नमस्ते", "नमस्कार",
    };
    private static readonly string[] Thanks =
    {
        "thanks", "thank you", "thank u", "thanku", "thankyou", "thx", "ty", "dhanyavad", "dhanyawad", "shukriya", "ok", "okay", "okk",
        "k", "theek hai", "thik hai", "accha", "achha", "acha", "done", "noted", "👍", "🙏", "धन्यवाद", "शुक्रिया", "ठीक है",
    };

    private static Regex Words(IEnumerable<string> words) =>
        new(@"(?<![\p{L}\p{N}])(" + string.Join("|", words.OrderByDescending(w => w.Length).Select(Regex.Escape)) + @")(?![\p{L}\p{N}])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex EmergencyRx = Words(Emergency);
    private static readonly Regex MedicalRx = Words(Medical);
    private static readonly Regex ComplaintRx = Words(Complaint);
    private static readonly Regex PriceRx = Words(Price);
    private static readonly Regex HoursRx = Words(Hours);
    private static readonly Regex AddressRx = Words(Address);
    private static readonly Regex BookingRx = Words(Booking);
    private static readonly Regex GreetingRx = Words(Greeting);
    private static readonly Regex ThanksRx = Words(Thanks);
    private static readonly Regex Money = new(@"₹|\brs\.?\s*\d", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>What an incoming message is about.</summary>
    public sealed class Reading
    {
        /// <summary>stop, emergency, medical, complaint, price, media, ask (one or more of AnswerKinds), thanks, greeting, other.</summary>
        public string Intent { get; init; } = "other";
        /// <summary>For Intent "ask": what they asked about, in AnswerKinds order.</summary>
        public List<string> Asks { get; init; } = new();
        /// <summary>Words that decided it, for the log.</summary>
        public string? Because { get; init; }
        /// <summary>For "ask": the message says more than the question (a long message): answer it, and a person reads the rest.</summary>
        public bool AlsoMore { get; init; }
        /// <summary>The text has a question mark, or starts like a question.</summary>
        public bool Question { get; init; }
    }

    public static Reading Read(string? type, string? text)
    {
        var t = (text ?? string.Empty).Trim();
        if (type is "reaction") return new Reading { Intent = "thanks" };
        if (type is not null and not "text" and not "button" and not "interactive")
            return t.Length > 0 && type is "image" or "document" or "video"
                ? Classify(t, media: true)
                : new Reading { Intent = "media", Because = "Sent a " + (type == "audio" ? "voice note" : type == "image" ? "photo" : type == "sticker" ? "sticker" : type) };
        if (t.Length == 0) return new Reading { Intent = "other" };
        return Classify(t, media: false);
    }

    private static Reading Classify(string t, bool media)
    {
        if (WaRules.IsStopWord(t)) return new Reading { Intent = "stop", Because = "Asked to stop messages" };
        Match m;
        if ((m = EmergencyRx.Match(t)).Success) return new Reading { Intent = "emergency", Because = $"Emergency: wrote \u201c{m.Value}\u201d" };
        if ((m = MedicalRx.Match(t)).Success) return new Reading { Intent = "medical", Because = "Medical question: " + m.Value };
        if ((m = ComplaintRx.Match(t)).Success) return new Reading { Intent = "complaint", Because = "Sounds like a complaint: " + m.Value };
        if ((m = PriceRx.Match(t)).Success || (m = Money.Match(t)).Success) return new Reading { Intent = "price", Because = "Asked about price or money: " + m.Value };
        if (media) return new Reading { Intent = "media", Because = "Sent a photo or file" };
        var asks = new List<string>();
        if (BookingRx.IsMatch(t)) asks.Add("booking");
        if (HoursRx.IsMatch(t)) asks.Add("hours");
        if (AddressRx.IsMatch(t)) asks.Add("address");
        var words = Regex.Split(t, @"\s+").Count(w => w.Length > 0);
        if (asks.Count > 0)
            return new Reading { Intent = "ask", Asks = asks, AlsoMore = words > 14, Because = "Asked about " + string.Join(" and ", asks.Select(KindName)) };
        // Only short messages are "just thanks" or "just hello"; anything longer is a question for a person.
        if (words <= 4 && ThanksRx.IsMatch(t) && !t.Contains('?')) return new Reading { Intent = "thanks" };
        if (words <= 5 && GreetingRx.IsMatch(t) && !t.Contains('?')) return new Reading { Intent = "greeting" };
        return new Reading { Intent = "other", Because = "A question the rules do not cover", Question = QuestionRx.IsMatch(t) };
    }

    private static readonly Regex QuestionRx = new(@"\?|^(how|what|when|where|which|who|why|can|do|does|is|are|kya|kaise|kab|kahan|kitna|kaun)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly string[] Priority = { "stop", "emergency", "medical", "complaint", "price", "media", "other", "ask", "greeting", "thanks" };

    /// <summary>
    /// Several messages sent together ("Hi" then "what are your timings?") are answered once: the most serious
    /// reading wins, and questions they asked are put together.
    /// </summary>
    public static Reading Merge(IEnumerable<Reading> readings)
    {
        var list = readings.ToList();
        if (list.Count == 0) return new Reading { Intent = "other" };
        var top = list.OrderBy(r => Array.IndexOf(Priority, r.Intent)).First();
        // A message the rules do not cover sent beside a question they do ("I'm from X hospital" + "timings?"):
        // answer the question, and a person reads the rest.
        var more = list.Any(r => r.Intent == "other" || r.AlsoMore);
        if (top.Intent == "other" && list.Any(r => r.Intent == "ask"))
            top = list.First(r => r.Intent == "ask");
        if (top.Intent != "ask") return top;
        var asks = AnswerKinds.Where(k => list.Any(r => r.Asks.Contains(k))).ToList();
        return new Reading { Intent = "ask", Asks = asks, AlsoMore = more, Because = "Asked about " + string.Join(" and ", asks.Select(KindName)) };
    }

    public static string KindName(string kind) => kind switch
    {
        "hours" => "timings",
        "address" => "the address",
        "booking" => "booking",
        "welcome" => "the welcome",
        "followup" => "the follow-up",
        "handover" => "the hand-over message",
        "drive" => "the reply to JOIN",
        "emergency" => "the emergency message",
        _ => kind,
    };

    /// <summary>The team's texts and limits.</summary>
    public sealed class Texts
    {
        public bool IsOn { get; init; }
        public string? Welcome { get; init; }
        public string? Hours { get; init; }
        public string? Address { get; init; }
        public string? Booking { get; init; }
        public string? Handover { get; init; }
        public string? Emergency { get; init; }
        public string? FollowUp { get; init; }
        /// <summary>The reply to JOIN (1,000-doctor drive).</summary>
        public string? Drive { get; init; }
        public int FollowUpAfterHours { get; init; } = 4;
        public int MaxPerDay { get; init; } = 3;

        public string? For(string kind) => Clean(kind switch
        {
            "welcome" => Welcome,
            "hours" => Hours,
            "address" => Address,
            "booking" => Booking,
            "handover" => Handover,
            "emergency" => Emergency,
            "followup" => FollowUp,
            "drive" => Drive,
            _ => null,
        });

        private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
    }

    /// <summary>What we know about the person when their message arrives.</summary>
    public sealed class Situation
    {
        /// <summary>Their first message, or the first after a long gap: they get the welcome.</summary>
        public bool IsNew { get; init; }
        public bool WindowOpen { get; init; } = true;
        /// <summary>A person on the team sent them a message within PersonTalking.</summary>
        public bool PersonTalking { get; init; }
        public bool OptedOut { get; init; }
        /// <summary>The message arrived more than TooLate ago.</summary>
        public bool TooOld { get; init; }
        public int AutoSentToday { get; init; }
        /// <summary>Kinds already sent to them automatically within NoRepeat.</summary>
        public IReadOnlyCollection<string> SentRecently { get; init; } = Array.Empty<string>();
    }

    public sealed class Decision
    {
        /// <summary>Replied / HandedOver / Skipped (nothing to do is Skipped with a reason, or "None" when not worth logging).</summary>
        public string Action { get; init; } = "None";
        public string? Reply { get; init; }
        /// <summary>The kinds of text in Reply, so they are not repeated.</summary>
        public List<string> Kinds { get; init; } = new();
        public bool NeedsPerson { get; init; }
        public bool Urgent { get; init; }
        public string? Reason { get; init; }
    }

    private static Decision Hand(string reason, bool urgent, string? reply, List<string> kinds) => new()
    {
        Action = "HandedOver", NeedsPerson = true, Urgent = urgent, Reason = reason, Reply = reply, Kinds = kinds,
    };

    /// <summary>
    /// What to do with one incoming message. Whether the auto-replies are on or not, a message that needs a person
    /// is marked so (the Enquiries list shows it); a reply is only sent when they are on, the window is open, a
    /// person is not already talking to them, the daily limit is not reached, and the team has written that text.
    /// </summary>
    public static Decision Decide(Reading r, Texts texts, Situation s)
    {
        if (r.Intent == "stop") return new Decision { Action = "Skipped", Reason = "They asked to stop messages." };
        if (s.OptedOut) return new Decision { Action = "None" };

        var forPerson = r.Intent switch
        {
            "emergency" => Cut(r.Because),
            "medical" => Cut(r.Because),
            "complaint" => Cut(r.Because),
            "price" => Cut(r.Because),
            "media" => Cut(r.Because),
            _ => null,
        };
        var urgent = r.Intent == "emergency";

        // Who may get an automatic message at all.
        string? quiet = !texts.IsOn ? "Auto-replies are off."
            : !s.WindowOpen ? "Outside WhatsApp's 24-hour window."
            : s.TooOld ? "The message is too old to answer automatically."
            : s.PersonTalking ? "A person on the team is already talking to them."
            : s.AutoSentToday >= Math.Max(1, texts.MaxPerDay) ? $"Already sent {s.AutoSentToday} automatic messages today."
            : null;

        var parts = new List<string>();
        var kinds = new List<string>();
        void Add(string kind)
        {
            if (s.SentRecently.Contains(kind)) return;
            var text = texts.For(kind);
            if (text == null) return;
            parts.Add(text);
            kinds.Add(kind);
        }
        string? Joined() => parts.Count == 0 ? null : string.Join("\n\n", parts);

        if (forPerson != null)
        {
            if (quiet == null)
            {
                if (s.IsNew && !urgent) Add("welcome");
                Add(urgent ? "emergency" : "handover");
            }
            return Hand(forPerson, urgent, quiet == null ? Joined() : null, kinds);
        }

        if (r.Intent == "ask")
        {
            var missing = r.Asks.Where(k => texts.For(k) == null).ToList();
            var repeated = r.Asks.Where(k => texts.For(k) != null && s.SentRecently.Contains(k)).ToList();
            if (quiet != null)
                return s.PersonTalking
                    ? new Decision { Action = "None" }
                    : Hand(Cut(r.Because) + (texts.IsOn ? ". " + quiet : string.Empty), false, null, kinds);
            if (s.IsNew) Add("welcome");
            foreach (var k in r.Asks) Add(k);
            if (missing.Count > 0 || repeated.Count > 0)
            {
                var why = missing.Count > 0
                    ? $"Asked about {string.Join(" and ", missing.Select(KindName))}; no answer is set for it."
                    : $"Asked about {string.Join(" and ", repeated.Select(KindName))} again after the automatic answer.";
                if (kinds.All(k => k == "welcome")) Add("handover");
                return Hand(why, false, Joined(), kinds);
            }
            if (r.AlsoMore)
                return Hand(Cut(r.Because) + " and wrote more: answered that automatically, a person should read the rest.", false, Joined(), kinds);
            return new Decision { Action = "Replied", Reply = Joined(), Kinds = kinds, Reason = Cut(r.Because) };
        }

        if (r.Intent == "thanks") return new Decision { Action = "None" };

        if (r.Intent == "greeting")
        {
            if (quiet != null || !s.IsNew) return new Decision { Action = "None" };
            Add("welcome");
            return parts.Count == 0 ? new Decision { Action = "None" } : new Decision { Action = "Replied", Reply = Joined(), Kinds = kinds, Reason = "A first hello" };
        }

        // Anything else is a question for a person (who will see it in the chat anyway if already talking to them).
        if (s.PersonTalking) return new Decision { Action = "None" };
        if (quiet == null)
        {
            if (s.IsNew) Add("welcome");
            Add("handover");
        }
        return Hand(r.Because ?? "A question the rules do not cover", false, quiet == null ? Joined() : null, kinds);
    }

    /// <summary>
    /// A doctor wrote JOIN (the 1,000-doctor drive). The chat always waits for a person, who calls them; the team's
    /// reply to JOIN goes out once, when the auto-replies are on and may send.
    /// </summary>
    public static Decision DecideJoin(Texts texts, Situation s, string? code, bool firstJoin)
    {
        var why = "Joined the 1,000-doctor drive" + (code != null ? $" ({code})" : string.Empty) + (firstJoin ? string.Empty : " again") + ": call them.";
        if (s.OptedOut) return Hand(why, false, null, new());
        var quiet = !texts.IsOn || !s.WindowOpen || s.TooOld || s.PersonTalking || s.AutoSentToday >= Math.Max(1, texts.MaxPerDay);
        var text = texts.For("drive");
        if (quiet || text == null || s.SentRecently.Contains("drive")) return Hand(why, false, null, new());
        return Hand(why, false, text, new() { "drive" });
    }

    /// <summary>
    /// A comment on a Facebook or Instagram post. Nothing is ever posted publicly by the CMS. A comment that asks for
    /// timings, the address or how to book can get one private message with the team's text (Meta allows one per
    /// comment, within 7 days); medical, price and complaint comments, emergencies and other questions wait for a
    /// person; praise, thanks and emoji need nothing.
    /// </summary>
    public static Decision DecideComment(Reading r, Texts texts, bool repliesOn, bool canPrivateReply, bool fresh)
    {
        switch (r.Intent)
        {
            case "stop":
            case "thanks":
            case "greeting":
                return new Decision { Action = "None" };
            case "emergency":
            case "medical":
            case "complaint":
            case "price":
                return Hand(Cut(r.Because), r.Intent == "emergency", null, new List<string>());
            case "media":
                return new Decision { Action = "None" };
            case "ask":
            {
                var ready = r.Asks.Where(k => texts.For(k) != null).ToList();
                if (!repliesOn || !canPrivateReply || !fresh || ready.Count == 0)
                {
                    var why = ready.Count < r.Asks.Count
                        ? $"Asked about {string.Join(" and ", r.Asks.Select(KindName))} in a comment; no answer is set for it."
                        : $"Asked about {string.Join(" and ", r.Asks.Select(KindName))} in a comment.";
                    return Hand(why, false, null, new List<string>());
                }
                var reply = string.Join("\n\n", ready.Select(k => texts.For(k)!));
                return ready.Count < r.Asks.Count || r.AlsoMore
                    ? Hand($"Asked about {string.Join(" and ", r.Asks.Select(KindName))} in a comment: answered what is set by private message, a person should read the rest.", false, reply, ready)
                    : new Decision { Action = "Replied", Reply = reply, Kinds = ready, Reason = Cut(r.Because) + " (private message)" };
            }
            default:
                return r.Question
                    ? Hand("A question on a post", false, null, new List<string>())
                    : new Decision { Action = "None" };
        }
    }

    /// <summary>
    /// Whether to send the one follow-up now: an open enquiry, nobody waiting on a person, we wrote last and they
    /// have been quiet for FollowUpAfterHours, no follow-up since they last wrote, and at least an hour of the
    /// 24-hour window left.
    /// </summary>
    public static bool FollowUpDue(Texts texts, string? stage, bool needsPerson, bool optedOut, DateTime? lastInboundAt, DateTime? lastOutAt,
        DateTime? followUpSentAt, DateTime now)
    {
        if (!texts.IsOn || texts.For("followup") == null || needsPerson || optedOut) return false;
        if (stage is not ("New" or "Talking")) return false;
        if (lastInboundAt == null || lastOutAt == null || lastOutAt <= lastInboundAt) return false;
        if (followUpSentAt != null && followUpSentAt >= lastInboundAt) return false;
        if (now - lastOutAt.Value < TimeSpan.FromHours(Math.Clamp(texts.FollowUpAfterHours, 1, 20))) return false;
        return now < lastInboundAt.Value + WaRules.ReplyWindow - TimeSpan.FromHours(1);
    }

    /// <summary>Checks a text before it is saved: the length WhatsApp allows, and no promises the CMS can't keep.</summary>
    public static string? CheckText(string kind, string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var t = text.Trim();
        if (t.Length > 1000) return $"The {KindName(kind)} text can be at most 1000 characters.";
        if (Regex.IsMatch(t, @"\{\{\s*\w*\s*\}\}")) return $"The {KindName(kind)} text is sent as written: remove the {{{{ }}}} placeholders.";
        return null;
    }

    private static string Cut(string? s) => s == null ? string.Empty : s.Length <= 180 ? s : s[..180];
}
