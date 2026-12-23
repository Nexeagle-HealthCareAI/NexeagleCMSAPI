using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using CMSAPI.Application.Models;

namespace CMSAPI.Application.Services;

/// <summary>
/// The rules for nexeagle.com's site content (script 57): which sections there are, what each may hold, and the text the
/// site shows from its own code until a section is first published (SiteContentDefaults.json, the same as the site).
/// </summary>
public static class SiteContentRules
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static readonly (string Key, string Name, string Where)[] Sections =
    {
        ("numbers", "Numbers on the homepage", "Home, footer"),
        ("customers", "Customers", "Customers, Who it's for, footer, home"),
        ("contact", "Contact details", "Header, footer, Contact, WhatsApp buttons, details Google reads"),
        ("faqs", "Questions and answers", "FAQs page and home"),
        ("notice", "Notice bar", "Top of every page"),
    };

    public static bool Known(string key) => Sections.Any(s => s.Key == key);

    private static readonly Lazy<Dictionary<string, JsonElement>> Defaults = new(() =>
    {
        using var s = typeof(SiteContentRules).Assembly.GetManifestResourceStream("SiteContentDefaults.json")
            ?? throw new InvalidOperationException("SiteContentDefaults.json is not embedded.");
        using var doc = JsonDocument.Parse(s);
        return doc.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone());
    });

    public static JsonElement Default(string key) => Defaults.Value[key];

    private static string? T(string? s, int max)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        var t = Regex.Replace(s.Trim(), @"[ \t]+", " ");
        return t.Length > max ? t[..max] : t;
    }

    private static bool LinkOk(string? u) =>
        u == null || (u.StartsWith('/') && !u.StartsWith("//")) ||
        (Uri.TryCreate(u, UriKind.Absolute, out var x) && (x.Scheme == Uri.UriSchemeHttps || x.Scheme == Uri.UriSchemeHttp));

    private static string Digits(string s) => new(s.Where(char.IsDigit).ToArray());

    private static string Initials(string name) =>
        string.Concat(name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => char.IsLetter(w[0])).Take(2).Select(w => char.ToUpperInvariant(w[0])));

    /// <summary>Checks and cleans one section. Returns the clean JSON, or an error in words.</summary>
    public static (JsonElement? Clean, string? Error) Check(string key, JsonElement value)
    {
        try
        {
            object clean;
            switch (key)
            {
                case "numbers":
                {
                    var n = value.Deserialize<SiteNumbers>(Json) ?? new();
                    var items = new List<SiteNumber>();
                    foreach (var i in n.Items)
                    {
                        var v = T(i.Value, 20); var l = T(i.Label, 80);
                        if (v == null && l == null) continue;
                        if (v == null || l == null) return (null, "Each number needs both the figure and what it counts.");
                        items.Add(new SiteNumber { Value = v, Label = l });
                    }
                    if (items.Count + (n.LiveSitesFromCustomers ? 1 : 0) > 4) return (null, "The homepage has room for up to four numbers.");
                    clean = new SiteNumbers { Items = items, LiveSitesFromCustomers = n.LiveSitesFromCustomers };
                    break;
                }
                case "customers":
                {
                    var c = value.Deserialize<SiteCustomers>(Json) ?? new();
                    var items = new List<SiteCustomer>();
                    foreach (var i in c.Items)
                    {
                        var name = T(i.Name, 150);
                        if (name == null) continue;
                        var type = T(i.Type, 80);
                        if (type == null) return (null, $"Say what kind of place {name} is, such as Hospital or Nursing home.");
                        var url = T(i.Url, 400); var logo = T(i.Logo, 400);
                        if (!LinkOk(url)) return (null, $"The link for {name} must start with https://.");
                        if (logo != null && !Regex.IsMatch(logo, @"^/assets/[A-Za-z0-9._/-]+\.(png|jpe?g|webp|svg)$")) return (null, $"The logo for {name} must be a picture already on the site, like /assets/sparsh_logo_resized.png. Leave it empty to show initials.");
                        var id = CareerRules.Slug(T(i.Id, 60) ?? name);
                        if (id.Length == 0 || items.Any(x => x.Id == id)) id = $"{id}-{items.Count + 1}".Trim('-');
                        items.Add(new SiteCustomer
                        {
                            Id = id, Name = name, Place = T(i.Place, 80), State = T(i.State, 60), Type = type, Url = url, Logo = logo,
                            Initials = (T(i.Initials, 3) ?? Initials(name)).ToUpperInvariant(), Shown = i.Shown,
                        });
                        if (items.Count == 40) break;
                    }
                    clean = new SiteCustomers { Items = items };
                    break;
                }
                case "contact":
                {
                    var c = value.Deserialize<SiteContact>(Json) ?? new();
                    var phone = T(c.Phone, 30); var wa = T(c.Whatsapp, 30); var email = T(c.Email, 120); var office = T(c.Office, 150); var li = T(c.Linkedin, 300);
                    if (phone == null || Digits(phone).Length is < 10 or > 15) return (null, "Give the phone number with its country code, like +91 80749 06808.");
                    if (wa == null || Digits(wa).Length is < 10 or > 15) return (null, "Give the WhatsApp number with its country code.");
                    if (!CareerRules.LooksLikeEmail(email)) return (null, "The email address does not look right.");
                    if (office == null) return (null, "Give the office: town, state and country.");
                    if (li != null && !LinkOk(li)) return (null, "The LinkedIn link must start with https://.");
                    clean = new SiteContact { Phone = phone, Whatsapp = wa, Email = email!, Office = office, Linkedin = li };
                    break;
                }
                case "faqs":
                {
                    var f = value.Deserialize<SiteFaqs>(Json) ?? new();
                    var items = new List<SiteFaq>();
                    foreach (var i in f.Items)
                    {
                        var q = T(i.Q, 200); var a = i.A?.Trim();
                        if (q == null && string.IsNullOrEmpty(a)) continue;
                        if (q == null || string.IsNullOrEmpty(a)) return (null, "Each question needs its answer, and each answer its question.");
                        if (a.Length > 1500) return (null, $"The answer to \"{q}\" is too long: keep it under 1,500 characters.");
                        items.Add(new SiteFaq { Q = q, A = a });
                        if (items.Count == 30) break;
                    }
                    if (items.Count == 0) return (null, "Keep at least one question.");
                    clean = new SiteFaqs { Items = items };
                    break;
                }
                case "notice":
                {
                    var n = value.Deserialize<SiteNotice>(Json) ?? new();
                    var text = T(n.Text, 160) ?? string.Empty; var linkText = T(n.LinkText, 40); var link = T(n.Link, 400);
                    if (n.On && text.Length == 0) return (null, "Write the notice before switching it on.");
                    if (!LinkOk(link)) return (null, "The notice link must start with / or https://.");
                    if ((linkText == null) != (link == null)) return (null, "Give the notice link both its words and its address, or neither.");
                    clean = new SiteNotice { On = n.On, Text = text, LinkText = linkText, Link = link };
                    break;
                }
                default:
                    return (null, "Unknown section.");
            }
            return (JsonSerializer.SerializeToElement(clean, Json), null);
        }
        catch (JsonException)
        {
            return (null, "That section could not be read. Reload the page and try again.");
        }
    }

    public static string Write(JsonElement e) => JsonSerializer.Serialize(e, Json);

    public static JsonElement Read(string json) { using var d = JsonDocument.Parse(json); return d.RootElement.Clone(); }

    public static bool Same(JsonElement a, JsonElement b) => Write(a) == Write(b);
}
