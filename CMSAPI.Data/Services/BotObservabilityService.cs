using System.Globalization;
using System.Text.Json;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using Microsoft.Extensions.Caching.Memory;

namespace CMSAPI.Data.Services;

/// <summary>
/// Turns the bot's LLM call log into the numbers the Bot health page shows: per task (calls, ok rate, p50/p95/p99,
/// fallback rate), per provider (calls answered, error kinds) and per hour. Read once per window and kept for 30 seconds.
/// </summary>
public class BotObservabilityService : IBotObservabilityService
{
    public static readonly int[] Windows = { 1, 6, 24, 72, 168 };   // hours; fixed in v1, no custom range
    public const int MaxRows = 100_000;                              // one read never returns more than this
    public const int P95TargetMs = 3000;                             // the end-to-end p95 target of the production design
    private static readonly TimeSpan CacheFor = TimeSpan.FromSeconds(30);

    private readonly IBotCallLogStore _store;
    private readonly IMemoryCache _cache;

    public BotObservabilityService(IBotCallLogStore store, IMemoryCache cache)
    {
        _store = store;
        _cache = cache;
    }

    public async Task<BotObsSummary> SummaryAsync(int hours)
    {
        if (!Windows.Contains(hours))
            throw new ArgumentOutOfRangeException(nameof(hours), $"hours must be one of {string.Join(", ", Windows)}");

        // Not cached when the read fails: the exception passes through and the next call tries again.
        return (await _cache.GetOrCreateAsync($"bot-obs:{hours}", async entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = CacheFor;
            var read = await _store.RecentAsync(hours, MaxRows);
            return Build(read, hours, DateTime.UtcNow);
        }))!;
    }

    // ── The numbers (pure, so they are tested without a database) ──────────────────────────────

    /// <summary>Nearest-rank percentile; null for an empty list.</summary>
    public static int? Percentile(IReadOnlyList<int> values, double pct)
    {
        if (values.Count == 0) return null;
        var ordered = values.OrderBy(v => v).ToList();
        var rank = Math.Max(1, (int)Math.Ceiling(pct / 100 * ordered.Count));
        return ordered[rank - 1];
    }

    private static double? Rate(int part, int whole) => whole == 0 ? null : Math.Round((double)part / whole, 4);

    private static IEnumerable<(string Provider, string Error)> FailedAttempts(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) yield break;
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json); } catch (JsonException) { yield break; }
        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Array) yield break;
            foreach (var a in doc.RootElement.EnumerateArray())
            {
                if (a.ValueKind != JsonValueKind.Object) continue;
                var err = a.TryGetProperty("err", out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null;
                var p = a.TryGetProperty("p", out var pv) && pv.ValueKind == JsonValueKind.String ? pv.GetString() : null;
                if (!string.IsNullOrEmpty(err) && !string.IsNullOrEmpty(p)) yield return (p, err);
            }
        }
    }

    public static BotObsSummary Build(BotCallLogRead read, int hours, DateTime nowUtc)
    {
        var rows = read.Rows;
        var summary = new BotObsSummary
        {
            WindowHours = hours,
            GeneratedAt = nowUtc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
            CallLogAvailable = !read.TableMissing,
            RowsInWindow = rows.Count,
            Truncated = read.Truncated,
            Target = new BotObsTarget { P95Ms = P95TargetMs },
        };

        summary.ByTask = rows.GroupBy(r => r.Task).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g =>
        {
            var times = g.Select(r => r.TotalMs).ToList();
            return new BotObsTaskRow
            {
                Task = g.Key, Calls = g.Count(),
                OkRate = Rate(g.Count(r => r.Ok), g.Count()),
                P50Ms = Percentile(times, 50), P95Ms = Percentile(times, 95), P99Ms = Percentile(times, 99),
                FallbackRate = Rate(g.Count(r => r.FellBack), g.Count()),
            };
        }).ToList();

        var answered = rows.Where(r => r.Ok && !string.IsNullOrEmpty(r.Provider))
            .GroupBy(r => r.Provider!).ToDictionary(g => g.Key, g => g.Count());
        var errors = new Dictionary<string, Dictionary<string, int>>();
        foreach (var row in rows)
            foreach (var (provider, error) in FailedAttempts(row.AttemptsJson))
            {
                if (!errors.TryGetValue(provider, out var kinds)) errors[provider] = kinds = new Dictionary<string, int>();
                kinds[error] = kinds.GetValueOrDefault(error) + 1;
            }
        summary.ByProvider = answered.Keys.Union(errors.Keys).OrderBy(p => p, StringComparer.Ordinal).Select(p => new BotObsProviderRow
        {
            Provider = p,
            CallsAsFinal = answered.GetValueOrDefault(p),
            Errors = errors.TryGetValue(p, out var k) ? k.OrderBy(x => x.Key, StringComparer.Ordinal).ToDictionary(x => x.Key, x => x.Value) : new(),
        }).ToList();

        summary.Hourly = rows.GroupBy(r => r.CreatedAt.ToString("yyyy-MM-dd'T'HH:00:00'Z'", CultureInfo.InvariantCulture))
            .OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => new BotObsHourRow
            {
                Hour = g.Key, Calls = g.Count(), P95Ms = Percentile(g.Select(r => r.TotalMs).ToList(), 95),
                Fallbacks = g.Count(r => r.FellBack), Errors = g.Count(r => !r.Ok),
            }).ToList();

        return summary;
    }
}
