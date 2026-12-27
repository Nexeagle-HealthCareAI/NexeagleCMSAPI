using System.Globalization;
using System.Text;
using CMSAPI.Application.Models;

namespace CMSAPI.Application.Services;

/// <summary>A Doctor records call list as Markdown, for Docs and for Claude (MARKETING-11).</summary>
public static class RecordCallListText
{
    public static string Markdown(RecordCallListDto list, DateOnly week)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# Call list: {list.Area}, week of {week.ToString("d MMMM yyyy", CultureInfo.InvariantCulture)}");
        sb.AppendLine();
        sb.AppendLine($"Caller: {list.Caller ?? "nobody set yet (set one in Doctor records → Quality)"}. {list.Rows.Count} to call.");
        sb.AppendLine();
        sb.AppendLine("Ask only what is listed. Save an answer only when the clinic confirms it on the call, in Doctor records → Quality → Call list. Nothing is taken from Google, JustDial, Practo or other directories.");
        sb.AppendLine();
        if (list.Rows.Count == 0) sb.AppendLine("Nothing to call this week.");
        else
        {
            sb.AppendLine("| Doctor or clinic | Phone | Town | What to ask |");
            sb.AppendLine("| --- | --- | --- | --- |");
            foreach (var r in list.Rows)
            {
                static string Cell(string? v) => (v ?? "").Replace("|", "/").Replace("\n", " ");
                var who = Cell(r.Name) + (string.IsNullOrWhiteSpace(r.Clinic) ? "" : $", {Cell(r.Clinic)}");
                sb.AppendLine($"| {who} | {Cell(r.Phone)} | {Cell(r.Town)} | {Cell(string.Join(" ", r.Findings.Select(f => f.Question).Distinct()))} |");
            }
        }
        if (list.NoPhone > 0)
        {
            sb.AppendLine();
            sb.AppendLine($"{list.NoPhone} more row{(list.NoPhone == 1 ? " has" : "s have")} something to check but no phone: ask at the clinic on a visit.");
        }
        return sb.ToString();
    }
}
