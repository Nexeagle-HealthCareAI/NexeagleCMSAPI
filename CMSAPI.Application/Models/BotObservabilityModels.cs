namespace CMSAPI.Application.Models;

/// <summary>One row of the bot's dbo.llm_call_log: a single LLM gateway call. Timings, providers and error kinds only; the table holds no message text or phone number.</summary>
public class BotCallLogRow
{
    public DateTime CreatedAt { get; set; }          // UTC
    public string Task { get; set; } = string.Empty;
    public bool Ok { get; set; }
    public string? Provider { get; set; }            // the provider that answered; null when the call failed
    public bool FellBack { get; set; }
    public int TotalMs { get; set; }
    public string? AttemptsJson { get; set; }        // [{"p":"groq","ms":412,"err":null,"status":200}, ...]
}

/// <summary>What one read of the call log returned. TableMissing: the bot's database has no dbo.llm_call_log yet (the call log is not set up there).</summary>
public class BotCallLogRead
{
    public List<BotCallLogRow> Rows { get; set; } = new();
    public bool Truncated { get; set; }
    public bool TableMissing { get; set; }
}

/// <summary>The numbers the Bot health page shows for a window of hours. Aggregates only.</summary>
public class BotObsSummary
{
    public int WindowHours { get; set; }
    public string GeneratedAt { get; set; } = string.Empty;
    /// <summary>False when the bot's database has no call-log table; true otherwise (the table can still be empty, see RowsInWindow).</summary>
    public bool CallLogAvailable { get; set; }
    public int RowsInWindow { get; set; }
    /// <summary>More rows than one read allows: the numbers cover only the newest ones.</summary>
    public bool Truncated { get; set; }
    public List<BotObsTaskRow> ByTask { get; set; } = new();
    public List<BotObsProviderRow> ByProvider { get; set; } = new();
    public List<BotObsHourRow> Hourly { get; set; } = new();
    public BotObsTarget Target { get; set; } = new();
}

public class BotObsTaskRow
{
    public string Task { get; set; } = string.Empty;
    public int Calls { get; set; }
    public double? OkRate { get; set; }
    public int? P50Ms { get; set; }
    public int? P95Ms { get; set; }
    public int? P99Ms { get; set; }
    public double? FallbackRate { get; set; }
}

public class BotObsProviderRow
{
    public string Provider { get; set; } = string.Empty;
    public int CallsAsFinal { get; set; }
    /// <summary>Every error kind seen on this provider's attempts (timeout, rate_limited, no_key, ...) and how often.</summary>
    public Dictionary<string, int> Errors { get; set; } = new();
}

public class BotObsHourRow
{
    public string Hour { get; set; } = string.Empty;   // UTC, "yyyy-MM-ddTHH:00:00Z"
    public int Calls { get; set; }
    public int? P95Ms { get; set; }
    public int Fallbacks { get; set; }
    public int Errors { get; set; }
}

public class BotObsTarget
{
    public int P95Ms { get; set; } = 3000;
}
