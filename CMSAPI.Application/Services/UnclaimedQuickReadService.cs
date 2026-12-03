using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace CMSAPI.Application.Services;

public interface IUnclaimedQuickReadService
{
    Task<QuickReadResult> ReadAsync(string? text, byte[]? image, string? imageType, CancellationToken ct);
}

/// <summary>What Quick add read from a signboard photo, a visiting card or pasted text. Only a draft: the person checks every field
/// before saving, and nothing is saved here.</summary>
public sealed class QuickReadResult
{
    public bool Ok { get; init; }
    public string? Error { get; init; }
    public string? DoctorName { get; init; }
    public string? Specialty { get; init; }
    public string? Qualifications { get; init; }
    public string? ClinicName { get; init; }
    public string? Address { get; init; }
    public string? City { get; init; }
    public string? Phone { get; init; }
    /// <summary>Lowercase "mobile" when the number looks like a personal mobile: the person must confirm it is the published
    /// reception number before it is used.</summary>
    public string? PhoneKind { get; init; }
    public List<QuickReadDay> Days { get; init; } = new();
    public decimal? Fee { get; init; }
    public List<string> Unsure { get; init; } = new();
}

public sealed record QuickReadDay(string Day, string From, string To);

/// <summary>
/// Quick add for unclaimed doctors: reads a photo of a signboard or visiting card, or text pasted from a clinic's website, into the
/// fields of a profile using Groq (Groq:ApiKey; Groq:VisionModel for photos, Groq:TextModel for text). The model is told to copy only
/// what is written and leave the rest empty. A signboard holds no patient data, and nothing about patients is ever sent.
/// </summary>
public class UnclaimedQuickReadService : IUnclaimedQuickReadService
{
    public const int MaxImageBytes = 4 * 1024 * 1024;
    public const string DefaultModel = "qwen/qwen3.8-27b";
    private static readonly string[] ImageTypes = { "image/jpeg", "image/png", "image/webp" };
    private static readonly string[] Days = { "Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun" };

    private readonly HttpClient _http;
    private readonly ILogger<UnclaimedQuickReadService> _logger;
    private readonly string? _apiKey;
    private readonly string _visionModel, _textModel;

    public UnclaimedQuickReadService(HttpClient http, IConfiguration config, ILogger<UnclaimedQuickReadService> logger)
    {
        _http = http;
        _logger = logger;
        var key = config["Groq:ApiKey"];
        _apiKey = string.IsNullOrWhiteSpace(key) || key.StartsWith("<") ? null : key;
        // Groq shut down llama-4-scout (17 Jul 2026) and llama-3.3-70b-versatile (16 Aug 2026). qwen3.8-27b reads both text and
        // photos and supports JSON mode; it is a Preview model on Groq, so both stay overridable from settings.
        _visionModel = config["Groq:VisionModel"] is { Length: > 0 } v ? v : DefaultModel;
        _textModel = config["Groq:TextModel"] is { Length: > 0 } t ? t : DefaultModel;
    }

    internal const string Instructions = """
        You read the details of one doctor in India from a clinic signboard, a visiting card or text from a clinic's website.
        Copy only what is written. Never guess. Leave a field null when it is not written or you cannot read it.
        Answer with one JSON object and nothing else:
        {"doctorName": string|null, "specialty": string|null, "qualifications": string|null, "clinicName": string|null,
         "address": string|null, "city": string|null, "phone": string|null,
         "days": [{"day": "Mon"|"Tue"|"Wed"|"Thu"|"Fri"|"Sat"|"Sun", "from": "HH:mm", "to": "HH:mm"}],
         "fee": number|null, "unsure": [names of fields you were not sure about]}
        Write the doctor's name as written, including "Dr.". Times are 24-hour. "Mon to Sat 10 am - 2 pm" is six days 10:00-14:00.
        "specialty" is the doctor's field of medicine (for example Orthopaedics, Psychiatry, Paediatrics, General Medicine), never the
        name of a clinic, hospital or centre. Take it from words such as "Orthopaedic Surgeon" or from the subject of a degree:
        "MS (Ortho)" is Orthopaedics, "MD (Psychiatry)" is Psychiatry, "DCH" is Paediatrics.
        "clinicName" is the name of the clinic, nursing home, hospital or centre where the doctor sits, such as "Bone and Joint Care".
        Put a field in "unsure" when you inferred it rather than read it word for word.
        Hindi text: write names and places in English letters.
        """;

    public async Task<QuickReadResult> ReadAsync(string? text, byte[]? image, string? imageType, CancellationToken ct)
    {
        if (_apiKey == null) return new QuickReadResult { Ok = false, Error = "Quick add needs the AI key (Groq:ApiKey) on this server. Fill in the form instead." };
        var hasImage = image is { Length: > 0 };
        if (!hasImage && string.IsNullOrWhiteSpace(text)) return new QuickReadResult { Ok = false, Error = "Add a photo or paste some text." };
        if (hasImage && image!.Length > MaxImageBytes) return new QuickReadResult { Ok = false, Error = "The photo is too large (up to 4 MB)." };
        if (hasImage && !ImageTypes.Contains(imageType)) return new QuickReadResult { Ok = false, Error = "Use a JPG, PNG or WebP photo." };

        object userContent = hasImage
            ? new object[]
            {
                new { type = "text", text = string.IsNullOrWhiteSpace(text) ? "Read this signboard or card." : "Read this signboard or card. Extra notes: " + Cut(text, 2000) },
                new { type = "image_url", image_url = new { url = $"data:{imageType};base64,{Convert.ToBase64String(image!)}" } },
            }
            : (object)Cut(text, 6000)!;
        var body = RequestBody(hasImage ? _visionModel : _textModel, userContent);

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.groq.com/openai/v1/chat/completions")
            {
                Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);
            using var response = await _http.SendAsync(request, ct);
            var raw = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("Quick add read failed: {Status} {Body}", (int)response.StatusCode, raw.Length > 300 ? raw[..300] : raw);
                return new QuickReadResult { Ok = false, Error = FailureMessage((int)response.StatusCode, raw) };
            }
            using var doc = JsonDocument.Parse(raw);
            var content = doc.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString() ?? "{}";
            return Parse(content);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            _logger.LogWarning(ex, "Quick add read failed.");
            return new QuickReadResult { Ok = false, Error = "The AI could not read this. Try again, or fill in the form." };
        }
    }

    /// <summary>What staff see when Groq refuses. A refused key or model is a server setting, not a bad photo, so it says so and names
    /// Groq's own reason (Groq's error messages carry no secrets), which lets whoever runs the server fix it without reading logs.</summary>
    public static string FailureMessage(int status, string raw)
    {
        string? reason = null;
        try { reason = JsonNode.Parse(raw)?["error"]?["message"]?.GetValue<string>(); } catch (Exception e) when (e is JsonException or InvalidOperationException) { }
        reason = reason is { Length: > 0 } r ? (r.Length > 160 ? r[..160] + "…" : r) : null;
        var why = reason is null ? $"Groq {status}" : $"Groq {status}: {reason}";
        return status switch
        {
            401 or 403 => $"The AI is not set up right on this server ({why}). Fill in the form, and ask whoever runs the server to check the Groq key.",
            404 => $"The AI model on this server is not available ({why}). Fill in the form, and ask whoever runs the server to set Groq:TextModel and Groq:VisionModel.",
            429 => "The AI is busy right now. Try again in a minute, or fill in the form.",
            _ => $"The AI could not read this ({why}). Try a clearer photo, or fill in the form.",
        };
    }

    /// <summary>The chat-completions request. Qwen models think before answering unless told not to, and the thinking would use up
    /// max_tokens, so they run with reasoning_effort "none": copying a signboard needs no reasoning.</summary>
    public static Dictionary<string, object> RequestBody(string model, object userContent)
    {
        var body = new Dictionary<string, object>
        {
            ["model"] = model,
            ["messages"] = new object[] { new { role = "system", content = Instructions }, new { role = "user", content = userContent } },
            ["response_format"] = new { type = "json_object" },
            ["temperature"] = 0,
            ["max_tokens"] = 700,
        };
        if (model.StartsWith("qwen/", StringComparison.OrdinalIgnoreCase)) body["reasoning_effort"] = "none";
        return body;
    }

    /// <summary>Turns the model's JSON into a draft, dropping anything malformed (a bad day or time is left out, not guessed).</summary>
    public static QuickReadResult Parse(string json)
    {
        JsonNode? n;
        try { n = JsonNode.Parse(json); } catch (JsonException) { n = null; }
        if (n is not JsonObject o) return new QuickReadResult { Ok = false, Error = "The AI answer could not be read. Fill in the form." };
        string? S(string k) => o[k] is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s) ? s.Trim() : null;

        var days = new List<QuickReadDay>();
        if (o["days"] is JsonArray arr)
            foreach (var d in arr.OfType<JsonObject>())
            {
                var name = ((d["day"] as JsonValue)?.ToString() ?? "").Trim();
                if (name.Length > 3) name = name[..3];
                var day = Days.FirstOrDefault(x => string.Equals(x, name, StringComparison.OrdinalIgnoreCase));
                var from = Time((d["from"] as JsonValue)?.ToString());
                var to = Time((d["to"] as JsonValue)?.ToString());
                if (day != null && from != null && to != null && days.All(x => x.Day != day)) days.Add(new QuickReadDay(day, from, to));
            }

        var phone = S("phone");
        // +91 98765 43210 is a mobile; 06454-222333 (an STD code) is a landline.
        var digits = new string((phone ?? "").Where(char.IsDigit).ToArray());
        if (digits.Length == 12 && digits.StartsWith("91")) digits = digits[2..];
        decimal? fee = o["fee"] is JsonValue fv && fv.TryGetValue<decimal>(out var f) && f >= 0 && f < 100000 ? f : null;
        return new QuickReadResult
        {
            Ok = true, DoctorName = S("doctorName"), Specialty = S("specialty"), Qualifications = S("qualifications"), ClinicName = S("clinicName"),
            Address = S("address"), City = S("city"), Phone = phone, PhoneKind = digits.Length == 10 && digits[0] >= '6' ? "mobile" : phone == null ? null : "landline",
            Days = days, Fee = fee,
            Unsure = o["unsure"] is JsonArray u ? u.OfType<JsonValue>().Select(x => x.ToString()).Where(x => x.Length > 0).ToList() : new(),
        };
    }

    private static string? Time(string? v)
    {
        v = v?.Trim();
        return TimeSpan.TryParseExact(v, new[] { @"h\:mm", @"hh\:mm" }, System.Globalization.CultureInfo.InvariantCulture, out var t) && t < TimeSpan.FromDays(1)
            ? t.ToString(@"hh\:mm") : null;
    }

    private static string? Cut(string? s, int max) => s == null ? null : s.Length <= max ? s : s[..max];
}
