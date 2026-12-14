using System.Text.Json;
using CMSAPI.Application.Models;

namespace CMSAPI.Application.Services;

/// <summary>
/// Doctors found on Google Maps, as a call list for adding them to Doctor Dekho (script 53). Each speciality is searched
/// in each town with the Places API (New), asking only for place IDs. Only the ID is kept, as Google's terms allow;
/// the name, address, phone and hours are read from Google when the list is shown. What the clinic confirms on the
/// phone is entered in Add a doctor by the team, never copied from Google.
/// </summary>
public static class PlaceLeadRules
{
    /// <summary>The towns searched first, with the name Google knows them by.</summary>
    public static readonly IReadOnlyList<(string Key, string Name, string Query)> Towns = new[]
    {
        ("purnia", "Purnia", "Purnia, Bihar, India"),
        ("kishanganj", "Kishanganj", "Kishanganj, Bihar, India"),
        ("katihar", "Katihar", "Katihar, Bihar, India"),
        ("araria", "Araria", "Araria, Bihar, India"),
        ("forbesganj", "Forbesganj", "Forbesganj, Bihar, India"),
    };

    /// <summary>What is searched in each town: each speciality as people type it, and hospitals (each can name all its doctors).</summary>
    public static readonly IReadOnlyList<(string Label, string Query)> Specialities = new[]
    {
        ("Hospital", "hospitals and nursing homes"),
        ("Doctor", "doctors"),
        ("General physician", "general physician"),
        ("Gynaecologist", "gynecologist"),
        ("Child specialist", "pediatrician child specialist"),
        ("Orthopaedic", "orthopedic doctor"),
        ("ENT", "ENT doctor"),
        ("Eye", "eye specialist ophthalmologist"),
        ("Skin", "dermatologist skin doctor"),
        ("Dentist", "dentist"),
        ("Heart", "cardiologist heart doctor"),
        ("Urologist", "urologist"),
        ("Neurologist", "neurologist"),
        ("Stomach", "gastroenterologist"),
        ("Psychiatrist", "psychiatrist"),
        ("Chest", "chest pulmonologist doctor"),
        ("Kidney", "nephrologist kidney doctor"),
        ("Surgeon", "general surgeon"),
        ("Physiotherapist", "physiotherapist"),
        ("Diabetes", "diabetologist"),
        ("Cancer", "cancer oncologist"),
        ("Neurosurgeon", "neurosurgeon"),
    };

    public static readonly IReadOnlyDictionary<string, string> Statuses = new Dictionary<string, string>
    {
        ["ToCall"] = "To call",
        ["NoAnswer"] = "No answer",
        ["CallBack"] = "Call back",
        ["Added"] = "Added to Doctor Dekho",
        ["Declined"] = "Did not want to be listed",
        ["NotADoctor"] = "Not a doctor or clinic",
        ["Closed"] = "Closed down",
    };

    /// <summary>Still to be done: called back or never reached.</summary>
    public static bool Open(string status) => status is "ToCall" or "NoAnswer" or "CallBack";

    public static (string Key, string Name, string Query)? Town(string? key)
    {
        var k = key?.Trim() ?? string.Empty;
        foreach (var t in Towns)
            if (string.Equals(t.Key, k, StringComparison.OrdinalIgnoreCase) || string.Equals(t.Name, k, StringComparison.OrdinalIgnoreCase)) return t;
        return null;
    }

    public static string Query(string speciality, string townQuery) => $"{speciality} in {townQuery}";

    /// <summary>Text Search body: India, up to 20 a page.</summary>
    public static string SearchBody(string query, string? pageToken) =>
        JsonSerializer.Serialize(pageToken == null
            ? new Dictionary<string, object> { ["textQuery"] = query, ["regionCode"] = "IN", ["pageSize"] = 20 }
            : new Dictionary<string, object> { ["textQuery"] = query, ["regionCode"] = "IN", ["pageSize"] = 20, ["pageToken"] = pageToken });

    public static bool ValidPlaceId(string? id) => !string.IsNullOrWhiteSpace(id) && id.Length <= 300 && id.All(c => char.IsLetterOrDigit(c) || c is '-' or '_');

    /// <summary>The place IDs in a Text Search answer and the next page's token; an error answer gives Google's message.</summary>
    public static (List<string> Ids, string? Next, string? Error) ReadSearch(int status, string body)
    {
        try
        {
            var root = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body).RootElement;
            if (status != 200)
            {
                var msg = root.TryGetProperty("error", out var e) && e.TryGetProperty("message", out var m) ? m.GetString() : null;
                return (new List<string>(), null, status == 0 ? "Google could not be reached." : $"Google answered {status}: {msg ?? "no reason given"}.");
            }
            var ids = root.TryGetProperty("places", out var ps) && ps.ValueKind == JsonValueKind.Array
                ? ps.EnumerateArray().Select(p => p.TryGetProperty("id", out var id) ? id.GetString() : null).Where(ValidPlaceId).Select(x => x!).ToList()
                : new List<string>();
            var next = root.TryGetProperty("nextPageToken", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
            return (ids, next, null);
        }
        catch (JsonException)
        {
            return (new List<string>(), null, "Google's answer could not be read.");
        }
    }

    /// <summary>A place's details as Google gives them now (shown, never stored).</summary>
    public static GooglePlaceNowDto? ReadDetails(string body)
    {
        try
        {
            var p = JsonDocument.Parse(body).RootElement;
            string? S(string n) => p.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            if (!p.TryGetProperty("id", out _)) return null;
            var name = p.TryGetProperty("displayName", out var dn) && dn.TryGetProperty("text", out var t) ? t.GetString() : null;
            var hours = p.TryGetProperty("regularOpeningHours", out var oh) && oh.TryGetProperty("weekdayDescriptions", out var wd) && wd.ValueKind == JsonValueKind.Array
                ? wd.EnumerateArray().Select(x => x.GetString() ?? string.Empty).Where(x => x != string.Empty).ToList() : new List<string>();
            return new GooglePlaceNowDto
            {
                Name = name ?? string.Empty,
                Address = S("formattedAddress"),
                Phone = S("nationalPhoneNumber") ?? S("internationalPhoneNumber"),
                MapsUrl = S("googleMapsUri"),
                Website = S("websiteUri"),
                Hours = hours,
                ClosedForGood = S("businessStatus") == "CLOSED_PERMANENTLY",
            };
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public const string DetailsFields = "id,displayName,formattedAddress,nationalPhoneNumber,internationalPhoneNumber,googleMapsUri,websiteUri,regularOpeningHours.weekdayDescriptions,businessStatus";
}
