using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using CMSAPI.Application.Models;
using CMSAPI.Domain.Entities;

namespace CMSAPI.Application.Services;

/// <summary>
/// Doctor records → Quality (MARKETING-11): what in the sheet needs a call. It places each row in an area (by its town,
/// a town inside the area, or its PIN code), then finds likely duplicates, towns spelt another way, PIN codes that don't
/// fit, missing details and phones that can't be right. Each finding comes with the question to ask the clinic.
/// It changes nothing: a person fixes rows after a call. Google places are left out (their details are Google's).
/// </summary>
public static class RecordQualityRules
{
    public const int NotReachedLimit = 2;
    public static readonly TimeSpan ConfirmedFor = TimeSpan.FromDays(90);

    public static readonly IReadOnlyDictionary<string, string> KindLabels = new Dictionary<string, string>
    {
        ["duplicate"] = "Likely the same as another row", ["spelling"] = "Town spelt another way", ["pin-format"] = "PIN code not six digits",
        ["pin-area"] = "PIN code doesn't fit the town", ["no-phone"] = "No phone", ["bad-phone"] = "Phone can't be right",
        ["shared-phone"] = "Same phone as unrelated rows", ["no-degree"] = "No degree", ["no-speciality"] = "No speciality", ["no-address"] = "No address",
    };

    public static List<string> List(string? csv) =>
        (csv ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Lower case, accents and punctuation gone, spaces collapsed.</summary>
    public static string Norm(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        var d = s.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder();
        foreach (var c in d)
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : ' ');
        return Regex.Replace(sb.ToString(), @"\s+", " ").Trim();
    }

    public static int Distance(string a, string b)
    {
        if (a == b) return 0;
        var prev = new int[b.Length + 1];
        var cur = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++) prev[j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            cur[0] = i;
            for (var j = 1; j <= b.Length; j++)
                cur[j] = Math.Min(Math.Min(cur[j - 1] + 1, prev[j] + 1), prev[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            (prev, cur) = (cur, prev);
        }
        return prev[b.Length];
    }

    /// <summary>Close enough to be the same word written differently: one letter off for short words, two for longer.</summary>
    public static bool Near(string a, string b) => a.Length >= 4 && b.Length >= 4 && Distance(a, b) <= (Math.Max(a.Length, b.Length) >= 8 ? 2 : 1);

    /// <summary>A name to compare: no Dr, titles or punctuation.</summary>
    public static string NameKey(string? name)
    {
        var n = Norm(name);
        n = Regex.Replace(n, @"\b(dr|doctor|prof|mr|mrs|ms|md|mohd|mohammad|mohammed|muhammad)\b", " ");
        return Regex.Replace(n, @"\s+", " ").Trim();
    }

    /// <summary>
    /// Nearly the same name: the same once titles go, a spelling slip, or initials that match full names
    /// ("S Alam" and "Shamim Alam").
    /// </summary>
    public static bool SameName(string? a, string? b)
    {
        var x = NameKey(a);
        var y = NameKey(b);
        if (x.Length < 3 || y.Length < 3) return false;
        if (x == y) return true;
        var xs = x.Split(' ');
        var ys = y.Split(' ');
        // A spelling slip counts only in full names: "A Khan" and "B Khan" differ by one letter but are two people.
        if (xs.All(w => w.Length > 1) && ys.All(w => w.Length > 1) && Near(x.Replace(" ", ""), y.Replace(" ", ""))) return true;
        if (xs.Length != ys.Length || xs[^1] != ys[^1] || xs[^1].Length < 3) return false;
        for (var i = 0; i < xs.Length - 1; i++)
        {
            var p = xs[i];
            var q = ys[i];
            if (p == q) continue;
            if (p.Length == 1 && q.StartsWith(p) || q.Length == 1 && p.StartsWith(q)) continue;
            return false;
        }
        return true;
    }

    public static string? Digits10(string? phone)
    {
        var d = Regex.Replace(phone ?? "", @"\D", "");
        return d.Length >= 10 ? d[^10..] : null;
    }

    public sealed record Placement(DoctorRecordArea? Area, string? Spelling, string? Canonical);

    /// <summary>
    /// The area a row belongs to: its town is the area or one of its towns (exactly, as another spelling, or one or two
    /// letters off), else its PIN code starts with one of the area's starts, else the rest of a state by PIN code.
    /// Spelling is how the row writes the town when it should be written as Canonical.
    /// </summary>
    public static Placement Place(string? town, string? pin, IReadOnlyList<DoctorRecordArea> areas)
    {
        var t = Norm(town);
        if (t.Length > 0)
        {
            foreach (var a in areas.Where(a => !a.IsRestOfState))
            {
                var names = new List<string> { a.Name };
                foreach (var name in names.Concat(List(a.Places)))
                    if (Norm(name) == t) return new(a, null, null);
                foreach (var sp in List(a.Spellings))
                    if (Norm(sp) == t) return new(a, town!.Trim(), a.Name);
            }
            foreach (var a in areas.Where(a => !a.IsRestOfState))
                foreach (var name in new[] { a.Name }.Concat(List(a.Places)))
                    if (Near(Norm(name).Replace(" ", ""), t.Replace(" ", ""))) return new(a, town!.Trim(), name);
        }
        var p = Regex.Replace(pin ?? "", @"\D", "");
        if (p.Length == 6)
        {
            var best = areas.Where(a => !a.IsRestOfState)
                .Select(a => (a, len: List(a.PinPrefixes).Where(x => p.StartsWith(x)).Select(x => x.Length).DefaultIfEmpty(0).Max()))
                .Where(x => x.len > 0).OrderByDescending(x => x.len).ThenBy(x => x.a.SortOrder).FirstOrDefault();
            if (best.a != null) return new(best.a, null, null);
            var rest = areas.FirstOrDefault(a => a.IsRestOfState && List(a.PinPrefixes).Any(x => p.StartsWith(x)));
            if (rest != null) return new(rest, null, null);
        }
        return new(null, null, null);
    }

    private static RecordFindingDto F(string kind, string text, string question) => new() { Kind = kind, Text = text, Question = question };

    /// <summary>What to check on one row, without duplicates and shared phones (those need the whole sheet).</summary>
    public static List<RecordFindingDto> RowFindings(DoctorRecordRowDto r, Placement place)
    {
        var f = new List<RecordFindingDto>();
        if (place.Spelling != null && place.Canonical != null && !string.Equals(place.Spelling, place.Canonical, StringComparison.OrdinalIgnoreCase))
            f.Add(F("spelling", $"Town written \"{place.Spelling}\"; the sheet writes it \"{place.Canonical}\".", $"Confirm the town: is it {place.Canonical}?"));
        var pin = Regex.Replace(r.Pincode ?? "", @"\D", "");
        if (!string.IsNullOrWhiteSpace(r.Pincode) && pin.Length != 6)
            f.Add(F("pin-format", $"PIN code \"{r.Pincode}\" is not six digits.", "Confirm the clinic's PIN code."));
        else if (pin.Length == 6 && place.Area is { IsRestOfState: false } area && !string.IsNullOrWhiteSpace(r.Town)
                 && !List(area.PinPrefixes).Any(x => pin.StartsWith(x)))
            f.Add(F("pin-area", $"PIN code {pin} doesn't start like {area.Name}'s ({string.Join(", ", List(area.PinPrefixes))}…).", "Confirm the clinic's PIN code and town."));
        if (string.IsNullOrWhiteSpace(r.Phone)) f.Add(F("no-phone", "No phone.", "Ask for the clinic's number for patients."));
        else if (DoctorRecordRules.Phone(r.Phone).Error != null)
            f.Add(F("bad-phone", $"Phone \"{r.Phone}\" can't be right.", "Confirm the clinic's phone number."));
        if (r.Kind != "Hospital")
        {
            if (string.IsNullOrWhiteSpace(r.Qualifications)) f.Add(F("no-degree", "No degree.", "Which degrees does the doctor hold (MBBS, MD, MS…)?"));
            if (string.IsNullOrWhiteSpace(r.Speciality)) f.Add(F("no-speciality", "No speciality.", "What is the doctor's speciality?"));
        }
        if (string.IsNullOrWhiteSpace(r.Address)) f.Add(F("no-address", "No address.", "What is the clinic's address and landmark?"));
        return f;
    }

    /// <summary>Both rows name the same clinic or hospital.</summary>
    public static bool SameClinic(DoctorRecordRowDto a, DoctorRecordRowDto b) => NameKey(a.Clinic) is { Length: > 2 } c && c == NameKey(b.Clinic);

    public static (string, string) PairKey(string a, string b) => string.CompareOrdinal(a, b) <= 0 ? (a, b) : (b, a);

    /// <summary>Rows that look like one doctor or hospital: the same phone, or nearly the same name in the same area.</summary>
    public static List<(DoctorRecordRowDto A, DoctorRecordRowDto B, string Why)> Duplicates(
        IReadOnlyList<(DoctorRecordRowDto Row, Placement Place)> rows, ISet<(string, string)> different)
    {
        var found = new Dictionary<(string, string), (DoctorRecordRowDto, DoctorRecordRowDto, string)>();
        void Add(DoctorRecordRowDto a, DoctorRecordRowDto b, string why)
        {
            var key = PairKey(a.Id, b.Id);
            if (a.Id == b.Id || different.Contains(key) || found.ContainsKey(key)) return;
            found[key] = string.CompareOrdinal(a.Id, b.Id) <= 0 ? (a, b, why) : (b, a, why);
        }
        foreach (var g in rows.Where(x => Digits10(x.Row.Phone) != null).GroupBy(x => Digits10(x.Row.Phone)))
        {
            var list = g.ToList();
            if (list.Count > 3) continue;   // one number on many rows: a shared line, reported on its own
            for (var i = 0; i < list.Count; i++)
                for (var j = i + 1; j < list.Count; j++)
                    if (SameName(list[i].Row.Name, list[j].Row.Name))
                        Add(list[i].Row, list[j].Row, "Same phone and a similar name");
                    // Different names at the same clinic: doctors who share the clinic's line, not one doctor twice.
                    else if (list.Count == 2 && !SameClinic(list[i].Row, list[j].Row))
                        Add(list[i].Row, list[j].Row, "Same phone");
        }
        foreach (var g in rows.Where(x => x.Place.Area != null && x.Row.Kind == "Doctor").GroupBy(x => x.Place.Area!.AreaId))
        {
            var list = g.OrderBy(x => NameKey(x.Row.Name)).ToList();
            for (var i = 0; i < list.Count; i++)
                for (var j = i + 1; j < list.Count; j++)
                    if (SameName(list[i].Row.Name, list[j].Row.Name)) Add(list[i].Row, list[j].Row, "Nearly the same name in the same area");
        }
        return found.Values.Select(v => (v.Item1, v.Item2, v.Item3)).ToList();
    }

    /// <summary>Numbers used on this many rows with different names are a shared line, not the clinic's own.</summary>
    public const int SharedPhoneRows = 4;
}
