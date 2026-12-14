using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CMSAPI.Application.Models;

namespace CMSAPI.Application.Services;

/// <summary>
/// Business profile rules, with no database or network: checking the facts, writing the texts made from them
/// (hours, address, booking, Instagram bio), and turning them into what WhatsApp, Google and Facebook take.
/// The CMS changes only what each platform lets an app change safely: a business's name and address on Google
/// and Facebook are left to a person (a new address can need verifying again), and Instagram's profile cannot be
/// changed by apps at all.
/// </summary>
public static class BrandRules
{
    public static readonly IReadOnlyDictionary<string, string> Brands = new Dictionary<string, string>
    {
        ["nexeagle"] = "NexEagle",
        ["doctordekho"] = "Doctor Dekho",
    };

    public static readonly string[] Channels = { "whatsapp", "google", "facebook", "instagram" };

    public static readonly string[] Days = { "MONDAY", "TUESDAY", "WEDNESDAY", "THURSDAY", "FRIDAY", "SATURDAY", "SUNDAY" };
    private static readonly string[] FbDays = { "mon", "tue", "wed", "thu", "fri", "sat", "sun" };

    public const int AboutMax = 139;          // WhatsApp "About"
    public const int DescriptionMax = 750;    // Google's description
    public const int WhatsAppDescriptionMax = 512;
    public const int FacebookAboutMax = 255;
    public const int InstagramBioMax = 150;

    private static readonly Regex Time = new(@"^([01]\d|2[0-3]):[0-5]\d$|^24:00$", RegexOptions.Compiled);
    private static readonly Regex Phone = new(@"^\+?[0-9][0-9 \-]{6,28}$", RegexOptions.Compiled);
    private static readonly Regex Pin = new(@"^[1-9][0-9]{5}$", RegexOptions.Compiled);

    // ── Hours ────────────────────────────────────────────────────────────────

    public static List<DayHours> ReadHours(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new();
        try
        {
            return (JsonSerializer.Deserialize<List<DayHours>>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? new())
                .Where(h => h != null && Days.Contains(h.Day)).ToList();
        }
        catch (JsonException) { return new(); }
    }

    public static string? WriteHours(IEnumerable<DayHours> hours)
    {
        var list = Sorted(hours);
        return list.Count == 0 ? null : JsonSerializer.Serialize(list, new JsonSerializerOptions(JsonSerializerDefaults.Web));
    }

    public static List<DayHours> Sorted(IEnumerable<DayHours> hours) =>
        hours.Select(h => new DayHours(h.Day.Trim().ToUpperInvariant(), h.Open.Trim(), h.Close.Trim()))
            .OrderBy(h => Array.IndexOf(Days, h.Day)).ThenBy(h => h.Open, StringComparer.Ordinal).ToList();

    private static int Minutes(string hhmm) => int.Parse(hhmm[..2], CultureInfo.InvariantCulture) * 60 + int.Parse(hhmm[3..], CultureInfo.InvariantCulture);

    public static string? CheckHours(IEnumerable<DayHours> hours)
    {
        var list = Sorted(hours);
        foreach (var h in list)
        {
            if (!Days.Contains(h.Day)) return $"\"{h.Day}\" is not a day of the week.";
            if (!Time.IsMatch(h.Open) || h.Open == "24:00" || !Time.IsMatch(h.Close)) return $"Use times like 09:00 and 18:00 ({Title(h.Day)}).";
            if (Minutes(h.Close) <= Minutes(h.Open)) return $"On {Title(h.Day)} the closing time must be after the opening time.";
        }
        foreach (var day in list.GroupBy(h => h.Day))
        {
            if (day.Count() > 2) return $"{Title(day.Key)} can have at most two opening spells (Facebook allows two).";
            var spells = day.ToList();
            if (spells.Count == 2 && Minutes(spells[1].Open) < Minutes(spells[0].Close)) return $"On {Title(day.Key)} the two spells overlap.";
        }
        return null;
    }

    private static string Title(string day) => day[..1] + day[1..].ToLowerInvariant();

    private static string Clock(string hhmm)
    {
        if (hhmm == "24:00") return "midnight";
        var m = Minutes(hhmm);
        var h = m / 60;
        var min = m % 60;
        var suffix = h < 12 ? "am" : "pm";
        var h12 = h % 12 == 0 ? 12 : h % 12;
        return min == 0 ? $"{h12} {suffix}" : $"{h12}:{min:00} {suffix}";
    }

    /// <summary>"Monday to Saturday: 9 am to 6 pm. Sunday: closed." Null when no hours are set.</summary>
    public static string? HoursText(IEnumerable<DayHours> hours)
    {
        var list = Sorted(hours);
        if (list.Count == 0) return null;
        string Of(string day)
        {
            var spells = list.Where(h => h.Day == day).ToList();
            return spells.Count == 0 ? "closed" : string.Join(" and ", spells.Select(s => $"{Clock(s.Open)} to {Clock(s.Close)}"));
        }
        var parts = new List<string>();
        var i = 0;
        while (i < Days.Length)
        {
            var text = Of(Days[i]);
            var j = i;
            while (j + 1 < Days.Length && Of(Days[j + 1]) == text) j++;
            var span = i == j ? Title(Days[i]) : j == i + 1 ? $"{Title(Days[i])} and {Title(Days[j])}" : $"{Title(Days[i])} to {Title(Days[j])}";
            parts.Add($"{span}: {text}.");
            i = j + 1;
        }
        return string.Join(" ", parts);
    }

    private static string HoursKey(IEnumerable<DayHours> hours) => string.Join(";", Sorted(hours).Select(h => $"{h.Day} {h.Open}-{h.Close}"));

    // ── Checking the facts ──────────────────────────────────────────────────

    public static string? Check(BrandProfileSave p)
    {
        if (string.IsNullOrWhiteSpace(p.Name)) return "The name is needed.";
        if (p.Name.Trim().Length > 100) return "The name can be at most 100 characters.";
        if (Len(p.About) > AboutMax) return $"\"About\" can be at most {AboutMax} characters (WhatsApp's limit).";
        if (Len(p.Description) > DescriptionMax) return $"The description can be at most {DescriptionMax} characters (Google's limit).";
        if (Len(p.Category) > 100) return "The category can be at most 100 characters.";
        if (!string.IsNullOrWhiteSpace(p.Phone) && !Phone.IsMatch(p.Phone.Trim())) return "Write the phone number with digits only, for example +91 90000 00000.";
        if (!string.IsNullOrWhiteSpace(p.Email) && (!p.Email.Contains('@') || p.Email.Trim().Contains(' ') || p.Email.Trim().Length > 128)) return "The email is not valid.";
        foreach (var (url, what) in new[] { (p.Website, "The website"), (p.MapsUrl, "The map link"), (p.BookingUrl, "The booking link") })
            if (!string.IsNullOrWhiteSpace(url) && !(url.Trim().StartsWith("https://", StringComparison.OrdinalIgnoreCase) || url.Trim().StartsWith("http://", StringComparison.OrdinalIgnoreCase)))
                return $"{what} must start with https://.";
        if (Len(p.Website) > 256) return "The website can be at most 256 characters.";
        if (!string.IsNullOrWhiteSpace(p.ReviewUrl) && CleanReviewUrl(p.ReviewUrl) == null)
            return "The Google review link must be a Google link, such as https://search.google.com/local/writereview?placeid=… or https://g.page/r/…/review.";
        if (!string.IsNullOrWhiteSpace(p.Pincode) && !Pin.IsMatch(p.Pincode.Trim())) return "The PIN code has six digits.";
        if (Len(p.AddressLine) > 200 || Len(p.Landmark) > 150) return "The address is too long.";
        return CheckHours(p.Hours ?? new());
    }

    private static int Len(string? s) => (s ?? string.Empty).Trim().Length;
    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : Regex.Replace(s.Trim(), @"[ \t]+", " ");

    /// <summary>What is missing, and where it is needed.</summary>
    public static List<ProfileCheckDto> Missing(BrandProfileSave p)
    {
        var list = new List<ProfileCheckDto>();
        void Need(string? value, string field, string label, string why)
        {
            if (string.IsNullOrWhiteSpace(value)) list.Add(new ProfileCheckDto { Field = field, Label = label, Why = why });
        }
        Need(p.About, "about", "About", "WhatsApp shows it under your name; it is also the Instagram bio.");
        Need(p.Description, "description", "Description", "Google and Facebook show it.");
        Need(p.Phone, "phone", "Phone", "Google and Facebook show it.");
        Need(p.Email, "email", "Email", "WhatsApp and Facebook show it.");
        Need(p.Website, "website", "Website", "Every channel links to it.");
        Need(AddressLine(p), "address", "Address", "WhatsApp shows it, and the address auto-reply uses it.");
        Need(p.MapsUrl, "maps", "Map link", "The address auto-reply sends it.");
        if ((p.Hours ?? new()).Count == 0)
            list.Add(new ProfileCheckDto { Field = "hours", Label = "Opening hours", Why = "Google and Facebook show them, and the timings auto-reply uses them." });
        Need(p.BookingUrl, "booking", "Booking link", "The booking auto-reply sends it; WhatsApp shows it as a second website.");
        Need(p.ReviewUrl, "review", "Google review link", "Doctor Dekho asks patients after a visit to review it on Google with this link. It fills itself once the Business Profile is linked in Google → Setup.");
        return list;
    }

    /// <summary>A Google review link as kept: https on a Google host (search.google.com, g.page, google.com/maps, maps.app.goo.gl), at most
    /// 500 characters; anything else is null.</summary>
    public static string? CleanReviewUrl(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Trim().Length > 500) return null;
        if (!Uri.TryCreate(value.Trim(), UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps) return null;
        var host = u.Host.ToLowerInvariant();
        var ok = host is "g.page" or "maps.app.goo.gl" or "goo.gl" or "google.com" or "google.co.in" or "www.google.co.in" || host.EndsWith(".google.com");
        return ok ? u.ToString() : null;
    }

    // ── Texts made from the facts ───────────────────────────────────────────

    public static string? AddressLine(BrandProfileSave p)
    {
        var place = string.Join(", ", new[] { p.AddressLine, p.Area, p.City, p.State }.Select(Clean).Where(s => s != null));
        var pin = Clean(p.Pincode);
        var line = pin == null ? place : place.Length == 0 ? pin : $"{place} {pin}";
        return string.IsNullOrWhiteSpace(line) ? null : line;
    }

    public static ProfileTextsDto Texts(BrandProfileSave p)
    {
        var hours = HoursText(p.Hours ?? new());
        var address = AddressLine(p);
        string? addressReply = null;
        if (address != null)
        {
            addressReply = $"Address: {address}.";
            if (Clean(p.Landmark) is { } landmark) addressReply += $" Landmark: {landmark}.";
            if (Clean(p.MapsUrl) is { } maps) addressReply += $"\nMap: {maps}";
        }
        string? booking = null;
        if (Clean(p.BookingUrl) is { } url)
        {
            booking = $"To book, use this link: {url}";
            if (Clean(p.Phone) is { } phone) booking += $"\nOr call {phone}.";
        }
        return new ProfileTextsDto
        {
            HoursReply = hours == null ? null : "Timings: " + hours,
            AddressReply = addressReply,
            BookingReply = booking,
            InstagramBio = Cut(Clean(p.About), InstagramBioMax),
        };
    }

    /// <summary>Cuts at a word boundary, with no ellipsis.</summary>
    public static string? Cut(string? s, int max)
    {
        if (s == null || s.Length <= max) return s;
        var cut = s[..max];
        var space = cut.LastIndexOf(' ');
        return (space > max / 2 ? cut[..space] : cut).TrimEnd(' ', ',', ';', '-');
    }

    // ── Comparing ───────────────────────────────────────────────────────────

    private static string Norm(string? s) => Regex.Replace((s ?? string.Empty).Trim(), @"\s+", " ");
    private static string NormUrl(string? s) => Norm(s).TrimEnd('/').ToLowerInvariant();
    private static string Digits(string? s)
    {
        var d = new string((s ?? string.Empty).Where(char.IsDigit).ToArray());
        return d.Length > 10 && d.StartsWith("91", StringComparison.Ordinal) ? d[^10..] : d.TrimStart('0');
    }

    private static FieldChangeDto Field(string label, string? now, string? then, Func<string?, string> norm) => new()
    {
        Label = label, Now = Clean(now), Then = Clean(then), Changes = Clean(then) != null && norm(now) != norm(then),
    };

    private static FieldChangeDto Text(string label, string? now, string? then) => Field(label, now, then, Norm);
    private static FieldChangeDto Url(string label, string? now, string? then) => Field(label, now, then, NormUrl);
    private static FieldChangeDto Tel(string label, string? now, string? then) => Field(label, now, then, Digits);

    private static FieldChangeDto HoursField(List<DayHours> now, List<DayHours> then) => new()
    {
        Label = "Opening hours", Now = HoursText(now), Then = HoursText(then), Changes = then.Count > 0 && HoursKey(now) != HoursKey(then),
    };

    // ── WhatsApp ────────────────────────────────────────────────────────────

    public static WaProfileDto ForWhatsApp(BrandProfileSave p, WaProfileDto current)
    {
        var sites = new[] { Clean(p.Website), Clean(p.BookingUrl) }.Where(s => s != null).Select(s => s!)
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToList();
        return new WaProfileDto
        {
            About = Clean(p.About) ?? current.About,
            Address = Cut(AddressLine(p), 256) ?? current.Address,
            Description = Cut(Clean(p.Description), WhatsAppDescriptionMax) ?? current.Description,
            Email = Clean(p.Email) ?? current.Email,
            Websites = sites.Count > 0 ? sites : current.Websites,
            Vertical = current.Vertical,
            PictureUrl = current.PictureUrl,
        };
    }

    public static List<FieldChangeDto> WhatsAppChanges(WaProfileDto now, WaProfileDto then) => new()
    {
        Text("About", now.About, then.About),
        Text("Address", now.Address, then.Address),
        Text("Description", now.Description, then.Description),
        Text("Email", now.Email, then.Email),
        Url("Websites", string.Join(" · ", now.Websites ?? new()), string.Join(" · ", then.Websites ?? new())),
    };

    // ── Google Business Profile ─────────────────────────────────────────────

    public static List<FieldChangeDto> GoogleChanges(BrandProfileSave p, Interfaces.GbpLocation now) => new()
    {
        Text("Description", now.Description, Clean(p.Description)),
        Tel("Phone", now.Phone, Clean(p.Phone)),
        Url("Website", now.Website, Clean(p.Website)),
        HoursField(now.Hours, Sorted(p.Hours ?? new())),
    };

    /// <summary>Name and address: a person changes them in Google (Google may ask to verify the business again).</summary>
    public static List<FieldChangeDto> GoogleByHand(BrandProfileSave p, Interfaces.GbpLocation now) => new[]
    {
        Text("Name", now.Title, Clean(p.Name)),
        Field("Address", now.Address, AddressLine(p), s => Norm(s).ToLowerInvariant().Replace(",", string.Empty)),
    }.Where(f => f.Changes).ToList();

    /// <summary>The patch and its updateMask for the fields that change. Null when nothing changes.</summary>
    public static (JsonObject Patch, string Mask)? GooglePatch(BrandProfileSave p, Interfaces.GbpLocation now)
    {
        var changes = GoogleChanges(p, now);
        var patch = new JsonObject();
        var mask = new List<string>();
        if (changes[0].Changes) { patch["profile"] = new JsonObject { ["description"] = Clean(p.Description) }; mask.Add("profile.description"); }
        if (changes[1].Changes)
        {
            patch["phoneNumbers"] = new JsonObject
            {
                ["primaryPhone"] = Clean(p.Phone),
                ["additionalPhones"] = new JsonArray(now.OtherPhones.Select(x => (JsonNode)JsonValue.Create(x)!).ToArray()),
            };
            mask.Add("phoneNumbers");
        }
        if (changes[2].Changes) { patch["websiteUri"] = Clean(p.Website); mask.Add("websiteUri"); }
        if (changes[3].Changes) { patch["regularHours"] = GoogleHours(p.Hours ?? new()); mask.Add("regularHours"); }
        return mask.Count == 0 ? null : (patch, string.Join(",", mask));
    }

    public static JsonObject GoogleHours(IEnumerable<DayHours> hours)
    {
        JsonObject T(string hhmm) => new() { ["hours"] = Minutes(hhmm) / 60, ["minutes"] = Minutes(hhmm) % 60 };
        return new JsonObject
        {
            ["periods"] = new JsonArray(Sorted(hours).Select(h => (JsonNode)new JsonObject
            {
                ["openDay"] = h.Day, ["openTime"] = T(h.Open), ["closeDay"] = h.Day, ["closeTime"] = T(h.Close),
            }).ToArray()),
        };
    }

    /// <summary>Google's regularHours, read back as DayHours (spells that run past midnight end at midnight).</summary>
    public static List<DayHours> FromGoogleHours(JsonElement regularHours)
    {
        var list = new List<DayHours>();
        if (regularHours.ValueKind != JsonValueKind.Object || !regularHours.TryGetProperty("periods", out var periods) || periods.ValueKind != JsonValueKind.Array)
            return list;
        static string T(JsonElement e, string name)
        {
            if (!e.TryGetProperty(name, out var t) || t.ValueKind != JsonValueKind.Object) return "00:00";
            var h = t.TryGetProperty("hours", out var hh) ? hh.GetInt32() : 0;
            var m = t.TryGetProperty("minutes", out var mm) ? mm.GetInt32() : 0;
            return $"{h:00}:{m:00}";
        }
        foreach (var p in periods.EnumerateArray())
        {
            var day = p.TryGetProperty("openDay", out var d) ? d.GetString() ?? string.Empty : string.Empty;
            var closeDay = p.TryGetProperty("closeDay", out var cd) ? cd.GetString() ?? day : day;
            if (!Days.Contains(day)) continue;
            var close = closeDay == day ? T(p, "closeTime") : "24:00";
            list.Add(new DayHours(day, T(p, "openTime"), close == "00:00" ? "24:00" : close));
        }
        return Sorted(list);
    }

    // ── Facebook ────────────────────────────────────────────────────────────

    public static List<FieldChangeDto> FacebookChanges(BrandProfileSave p, Interfaces.MetaPageProfile now) => new()
    {
        Text("About", now.About, Cut(Clean(p.About), FacebookAboutMax)),
        Text("Description", now.Description, Clean(p.Description)),
        Tel("Phone", now.Phone, Clean(p.Phone)),
        Url("Website", now.Website, Clean(p.Website)),
        Field("Email", now.Email, Clean(p.Email), s => Norm(s).ToLowerInvariant()),
        HoursField(FromFacebookHours(now.Hours), Sorted(p.Hours ?? new())),
    };

    public static List<FieldChangeDto> FacebookByHand(BrandProfileSave p, Interfaces.MetaPageProfile now) => new[]
    {
        Text("Name", now.Name, Clean(p.Name)),
        Field("Address", now.Address, AddressLine(p), s => Norm(s).ToLowerInvariant().Replace(",", string.Empty)),
    }.Where(f => f.Changes).ToList();

    /// <summary>The Page fields to send (only the ones that change).</summary>
    public static Dictionary<string, string> FacebookFields(BrandProfileSave p, Interfaces.MetaPageProfile now)
    {
        var c = FacebookChanges(p, now);
        var f = new Dictionary<string, string>();
        if (c[0].Changes) f["about"] = Cut(Clean(p.About), FacebookAboutMax)!;
        if (c[1].Changes) f["description"] = Clean(p.Description)!;
        if (c[2].Changes) f["phone"] = Clean(p.Phone)!;
        if (c[3].Changes) f["website"] = Clean(p.Website)!;
        if (c[4].Changes) f["emails"] = new JsonArray(JsonValue.Create(Clean(p.Email))).ToJsonString();
        if (c[5].Changes) f["hours"] = FacebookHours(p.Hours ?? new()).ToJsonString();
        return f;
    }

    public static JsonObject FacebookHours(IEnumerable<DayHours> hours)
    {
        var o = new JsonObject();
        foreach (var day in Sorted(hours).GroupBy(h => h.Day))
        {
            var key = FbDays[Array.IndexOf(Days, day.Key)];
            var n = 1;
            foreach (var h in day)
            {
                o[$"{key}_{n}_open"] = h.Open;
                o[$"{key}_{n}_close"] = h.Close == "24:00" ? "23:59" : h.Close;
                n++;
            }
        }
        return o;
    }

    public static List<DayHours> FromFacebookHours(Dictionary<string, string> hours)
    {
        var list = new List<DayHours>();
        for (var d = 0; d < FbDays.Length; d++)
            for (var n = 1; n <= 2; n++)
                if (hours.TryGetValue($"{FbDays[d]}_{n}_open", out var open) && hours.TryGetValue($"{FbDays[d]}_{n}_close", out var close))
                    list.Add(new DayHours(Days[d], open, close == "23:59" ? "24:00" : close));
        return Sorted(list);
    }

    // ── Instagram (read only) ───────────────────────────────────────────────

    public static List<FieldChangeDto> InstagramByHand(BrandProfileSave p, Interfaces.MetaPageProfile now) => new[]
    {
        Text("Bio", now.IgBiography, Texts(p).InstagramBio),
        Url("Website", now.IgWebsite, Clean(p.BookingUrl) ?? Clean(p.Website)),
    }.Where(f => f.Changes).ToList();
}
