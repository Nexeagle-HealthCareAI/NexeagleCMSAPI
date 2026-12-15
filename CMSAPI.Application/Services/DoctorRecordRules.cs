using System.Text.RegularExpressions;
using CMSAPI.Application.Models;

namespace CMSAPI.Application.Services;

/// <summary>
/// Doctor Dekho → Doctor records (script 55): one sheet of every doctor and hospital the team knows. Rows come from
/// three places: Doctor Dekho's own doctors (partner and unclaimed, read from DoctorPresence, edited where they live),
/// the rows the team types in (DoctorRecords), and the places found on Google still to call (GooglePlaceLeads, where
/// only Google's place ID is kept; Google's name, address and phone are shown on request, never saved or exported).
/// </summary>
public static class DoctorRecordRules
{
    public const int MaxImport = 500;

    /// <summary>What a typed-in row can be, and how the sheet says it.</summary>
    public static readonly IReadOnlyDictionary<string, string> Statuses = new Dictionary<string, string>
    {
        ["Confirmed"] = "Confirmed on call",
        ["ToCheck"] = "To check",
        ["Added"] = "On Doctor Dekho",
        ["NotListing"] = "Does not want to be listed",
        ["Archived"] = "Archived",
    };

    public static readonly IReadOnlyDictionary<string, string> Sources = new Dictionary<string, string>
    {
        ["DoctorDekho"] = "Doctor Dekho",
        ["Unclaimed"] = "Unclaimed",
        ["Call"] = "Confirmed on call",
        ["Import"] = "Imported",
        ["Manual"] = "Added by hand",
        ["Google"] = "Google, to call",
    };

    // The same town spelt the way people and Google spell it, shown once.
    private static readonly Dictionary<string, string> TownAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["purnea"] = "Purnia", ["purniya"] = "Purnia", ["poornia"] = "Purnia",
        ["farbisganj"] = "Forbesganj", ["dlakhola"] = "Dalkhola",
    };

    /// <summary>A town as the sheet shows it: trimmed, the usual spelling, a capital first letter.</summary>
    public static string? Town(string? town)
    {
        var t = Clean(town, 80);
        if (t == null) return null;
        if (TownAliases.TryGetValue(t, out var known)) return known;
        return char.ToUpperInvariant(t[0]) + t[1..];
    }

    /// <summary>Trimmed, inner spaces collapsed, cut to the column's size; null when empty.</summary>
    public static string? Clean(string? value, int max)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var v = Regex.Replace(value.Trim(), @"\s+", " ");
        return v.Length > max ? v[..max] : v;
    }

    /// <summary>An Indian mobile written 98765 43210; a landline with its STD code as typed; an error when it has too few or too many digits.</summary>
    public static (string? Phone, string? Error) Phone(string? raw)
    {
        var v = Clean(raw, 30);
        if (v == null) return (null, null);
        var digits = Regex.Replace(v, @"\D", string.Empty);
        static bool Mobile(string d) => d.Length == 10 && d[0] is >= '6' and <= '9';
        if (digits.Length == 12 && digits.StartsWith("91") && Mobile(digits[2..])) digits = digits[2..];
        // A number written with a leading 0 is kept as typed: 0 then an STD code is a landline, and a landline can look like a mobile once the 0 goes.
        if (Mobile(digits)) return ($"{digits[..5]} {digits[5..]}", null);
        if (digits.Length is >= 6 and <= 15) return (v, null);   // a landline with its STD code, written as given
        return (null, $"\"{v}\" is not a phone number.");
    }

    /// <summary>Checks a row before it is saved and returns it cleaned, or the first problem in plain words.</summary>
    public static (DoctorRecordSave? Row, string? Error) Check(DoctorRecordSave s)
    {
        var name = Clean(s.Name, 200);
        if (name == null) return (null, "Give the doctor's or hospital's name.");
        var kind = string.Equals(s.Kind, "Hospital", StringComparison.OrdinalIgnoreCase) ? "Hospital" : "Doctor";
        var (phone, phoneError) = Phone(s.Phone);
        if (phoneError != null) return (null, phoneError);
        var pin = Clean(s.Pincode, 10);
        if (pin != null)
        {
            pin = Regex.Replace(pin, @"\s", string.Empty);
            if (!Regex.IsMatch(pin, @"^[1-9]\d{5}$")) return (null, $"PIN \"{s.Pincode}\" should be 6 digits.");
        }
        var status = string.IsNullOrWhiteSpace(s.Status) ? "Confirmed" : s.Status.Trim();
        if (!Statuses.ContainsKey(status)) return (null, $"Status is one of: {string.Join(", ", Statuses.Keys)}.");
        return (new DoctorRecordSave
        {
            Kind = kind, Name = name, Qualifications = Clean(s.Qualifications, 300), Speciality = Clean(s.Speciality, 120),
            Clinic = Clean(s.Clinic, 200), Address = Clean(s.Address, 400), Town = Town(s.Town), Pincode = pin, Phone = phone,
            PlaceId = Clean(s.PlaceId, 300), Status = status, Note = Clean(s.Note, 500),
        }, null);
    }

    /// <summary>Two rows are the same doctor when the name matches and so does the phone, or the clinic and town.</summary>
    public static string SameKey(string? name, string? phone, string? clinic, string? town)
    {
        static string N(string? v) => Regex.Replace((v ?? string.Empty).ToLowerInvariant(), @"^dr\.?\s+|[^a-z0-9]", string.Empty);
        var digits = Regex.Replace(phone ?? string.Empty, @"\D", string.Empty);
        if (digits.Length > 10) digits = digits[^10..];
        return digits.Length >= 6 ? $"{N(name)}|{digits}" : $"{N(name)}|{N(clinic)}|{N(Town(town))}";
    }

    /// <summary>What a Doctor Dekho page lacks, read from the feed's list, in words.</summary>
    public static List<string> Gaps(string? gaps) =>
        (gaps ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    /// <summary>Sheet order: town, then speciality, then name; rows with no town last.</summary>
    public static List<DoctorRecordRowDto> Sort(IEnumerable<DoctorRecordRowDto> rows) =>
        rows.OrderBy(r => r.Town == null ? 1 : 0).ThenBy(r => r.Town).ThenBy(r => r.Speciality ?? "~").ThenBy(r => r.Name ?? "~").ToList();
}
