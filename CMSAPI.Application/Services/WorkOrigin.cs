namespace CMSAPI.Application.Services;

/// <summary>
/// Where the current change to the Daily Work Board comes from. The Claude connector sets it to "claude" for
/// the length of one request, and WorkService stamps it on the history rows and comments it writes, so the
/// board can show "via Claude". Unset (null) for everything done in the CMS itself.
/// </summary>
public static class WorkOrigin
{
    public const string Claude = "claude";

    private static readonly AsyncLocal<string?> Current = new AsyncLocal<string?>();

    public static string? Via => Current.Value;

    /// <summary>Marks everything done until the returned scope is disposed.</summary>
    public static IDisposable Use(string via)
    {
        var before = Current.Value;
        Current.Value = via;
        return new Reset(before);
    }

    private sealed class Reset : IDisposable
    {
        private readonly string? _before;
        public Reset(string? before) => _before = before;
        public void Dispose() => Current.Value = _before;
    }
}
