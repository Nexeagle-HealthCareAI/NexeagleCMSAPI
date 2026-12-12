using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using CMSAPI.Application.Models;

namespace CMSAPI.Application.Services;

/// <summary>
/// One area of the CMS that Claude can work in (the Daily Work Board, the Health Wiki, Keywords...). Each area
/// lists only the tools the person's CMS role allows, and checks the role again when a tool is called, so
/// Claude can never do more than the person could do on the screen.
/// </summary>
public interface ICmsToolSet
{
    IEnumerable<BoardTool> List(ConnectedUser u);
    bool Handles(string name);
    Task<BoardToolResult> CallAsync(ConnectedUser u, string name, JsonElement args);
}

/// <summary>Shared pieces for the areas: describing tools, reading arguments, and writing answers.</summary>
public static class CmsToolKit
{
    public sealed class InputException : Exception
    {
        public InputException(string message) : base(message) { }
    }

    public static bool Has(ConnectedUser u, string permission) => u.Permissions.Contains(permission);

    public static string? Str(JsonElement args, string name) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    public static string Need(JsonElement args, string name)
    {
        var v = Str(args, name);
        return string.IsNullOrWhiteSpace(v) ? throw new InputException($"{name} is needed.") : v.Trim();
    }

    public static bool Bool(JsonElement args, string name) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    public static int Int(JsonElement args, string name, int fallback, int min, int max)
    {
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(name, out var v)) return fallback;
        var n = v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i
            : v.ValueKind == JsonValueKind.String && int.TryParse(v.GetString(), out var j) ? j : fallback;
        return Math.Clamp(n, min, max);
    }

    public static Guid NeedId(JsonElement args, string name)
    {
        var v = Need(args, name);
        return Guid.TryParse(v, out var id) ? id : throw new InputException($"{name} \"{v}\" is not an id from an earlier answer.");
    }

    public static DateOnly? Day(JsonElement args, string name)
    {
        var v = Str(args, name);
        if (string.IsNullOrWhiteSpace(v)) return null;
        return DateOnly.TryParseExact(v.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d : throw new InputException($"\"{v}\" is not a date. Use yyyy-MM-dd, e.g. {TodayIndia():yyyy-MM-dd}.");
    }

    public static DateOnly TodayIndia() => DateOnly.FromDateTime(DateTime.UtcNow.AddHours(5.5));

    public static JsonObject S(string description) => new JsonObject { ["type"] = "string", ["description"] = description };
    public static JsonObject B(string description) => new JsonObject { ["type"] = "boolean", ["description"] = description };
    public static JsonObject N(string description) => new JsonObject { ["type"] = "integer", ["description"] = description };
    public static JsonObject E(string description, params string[] values)
    {
        var list = new JsonArray();
        foreach (var v in values) list.Add(v);
        return new JsonObject { ["type"] = "string", ["enum"] = list, ["description"] = description };
    }

    public static BoardTool Tool(string name, string title, string description, bool readOnly, params (string Name, JsonObject Schema, bool Required)[] props)
    {
        var properties = new JsonObject();
        var required = new JsonArray();
        foreach (var p in props)
        {
            // A schema shared between tools (one 'from' field for every Google tool, say) is copied, since a JSON node can have only one parent.
            properties[p.Name] = p.Schema.Parent is null ? p.Schema : p.Schema.DeepClone();
            if (p.Required) required.Add(p.Name);
        }
        var schema = new JsonObject { ["type"] = "object", ["properties"] = properties, ["additionalProperties"] = false };
        if (required.Count > 0) schema["required"] = required;
        return new BoardTool { Name = name, Title = title, Description = description, InputSchema = schema, ReadOnly = readOnly };
    }

    private static readonly JsonSerializerOptions Compact = new JsonSerializerOptions(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false,
    };

    /// <summary>Longest answer sent back, so one call cannot flood the conversation.</summary>
    public const int MaxAnswer = 30_000;

    /// <summary>The CMS's own data as compact JSON, with a note on top; cut short (and said so) when very long.</summary>
    public static BoardToolResult Json(string note, object? data)
    {
        var text = data is JsonNode node ? node.ToJsonString(Compact) : JsonSerializer.Serialize(data, Compact);
        if (text.Length > MaxAnswer) text = text.Substring(0, MaxAnswer) + " …(cut short: ask for less, e.g. a filter or a smaller limit)";
        return BoardToolResult.Ok(note + "\n" + text);
    }

    public static BoardToolResult FromResult<T>(WorkResult<T> r, string note) =>
        r.Ok ? Json(note, r.Data) : BoardToolResult.Fail(r.Message ?? "The CMS could not do that.");
}
