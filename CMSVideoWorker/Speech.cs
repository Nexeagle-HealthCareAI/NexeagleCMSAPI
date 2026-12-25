using System.Net.Http.Headers;

namespace CMSVideoWorker;

/// <summary>
/// A video's sound written out by Groq's Whisper, with every word and sentence timed, so Claude can cut pauses and
/// retakes and captions land on the right moment. The sound is sent small (mono, 16 kHz, 32 kbps MP3) and not kept.
/// </summary>
public class Speech
{
    private readonly IHttpClientFactory _http;
    private readonly ILogger<Speech> _logger;
    private readonly string? _key;
    private readonly string _model;
    private readonly string _baseUrl;

    public Speech(IHttpClientFactory http, IConfiguration config, ILogger<Speech> logger)
    {
        _http = http;
        _logger = logger;
        _key = config["Groq:ApiKey"];
        _model = config["Groq:SpeechModel"] is { Length: > 0 } m ? m : "whisper-large-v3";
        _baseUrl = config["Groq:BaseUrl"] is { Length: > 0 } b ? b.TrimEnd('/') : "https://api.groq.com/openai/v1";
    }

    public bool Configured => !string.IsNullOrWhiteSpace(_key);

    /// <summary>Whisper's language code. Hinglish has none: Whisper follows the hint, written in Latin letters.</summary>
    public static string? Language(string lang) => lang switch { "hi" => "hi", "en" => "en", _ => null };

    /// <summary>Words Whisper should expect, so the brand and product names come out spelt right.</summary>
    public static string Hint(string brand, string lang) => (brand, lang) switch
    {
        ("doctordekho", "hi") => "डॉक्टर देखो, डॉक्टर, अपॉइंटमेंट, व्हाट्सएप, मरीज़, अस्पताल, बिहार, पूर्णिया।",
        ("doctordekho", _) => "Doctor Dekho, doctor, appointment, WhatsApp, patient, hospital, Bihar, Purnia.",
        (_, "hi") => "नेक्सईगल, 1HMS, डॉक्टर देखो, वीटा, अस्पताल, क्लिनिक, डॉक्टर, ABDM, मरीज़।",
        _ => "NexEagle, 1HMS, 1RAD, Doctor Dekho, Vita, hospital management, clinic, ABDM, OPD, patient.",
    };

    public async Task<string> TranscribeAsync(string mp3Path, string lang, string hint, CancellationToken ct)
    {
        if (!Configured) throw new InvalidOperationException("Speech to text is off: set Groq__ApiKey.");
        using var form = new MultipartFormDataContent();
        await using var audio = File.OpenRead(mp3Path);
        var file = new StreamContent(audio);
        file.Headers.ContentType = new MediaTypeHeaderValue("audio/mpeg");
        form.Add(file, "file", "video.mp3");
        form.Add(new StringContent(_model), "model");
        form.Add(new StringContent("verbose_json"), "response_format");
        form.Add(new StringContent("word"), "timestamp_granularities[]");
        form.Add(new StringContent("segment"), "timestamp_granularities[]");
        form.Add(new StringContent("0"), "temperature");
        if (Language(lang) is { } code) form.Add(new StringContent(code), "language");
        if (!string.IsNullOrWhiteSpace(hint)) form.Add(new StringContent(hint), "prompt");
        using var req = new HttpRequestMessage(HttpMethod.Post, _baseUrl + "/audio/transcriptions") { Content = form };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _key);
        using var res = await _http.CreateClient("groq").SendAsync(req, ct);
        var body = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode)
        {
            _logger.LogWarning("Groq speech returned {Status}: {Body}", (int)res.StatusCode, body.Length > 400 ? body[..400] : body);
            throw new InvalidOperationException((int)res.StatusCode switch
            {
                401 => "The Groq API key was refused. Check Groq__ApiKey on the server.",
                413 => "The sound is too long to write out in one go. Keep recordings under 20 minutes.",
                429 => "Speech to text is busy just now. It will try again in a few minutes.",
                _ => $"Speech to text answered {(int)res.StatusCode}. It will try again.",
            });
        }
        return body;
    }
}
