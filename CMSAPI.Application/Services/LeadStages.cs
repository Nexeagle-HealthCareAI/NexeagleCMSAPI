namespace CMSAPI.Application.Services;

/// <summary>
/// The lead funnel's stages for hospitals and doctors (script 68): Enquiry → Talking → Demo booked → Demo done →
/// Onboarding → Live → Paying, and Lost at any point with a reason. The old names (New, Contacted, Demo Scheduled,
/// Demo Done, Negotiation, Closed Won, Closed Lost) are read as the new ones, so nothing written before breaks.
/// </summary>
public static class LeadStages
{
    public const string Enquiry = "Enquiry";
    public const string Talking = "Talking";
    public const string DemoBooked = "Demo booked";
    public const string DemoDone = "Demo done";
    public const string Onboarding = "Onboarding";
    public const string Live = "Live";
    public const string Paying = "Paying";
    public const string Lost = "Lost";

    /// <summary>Won stages, for database queries (Onboarding, Live, Paying).</summary>
    public static readonly string[] WonStages = { Onboarding, Live, Paying };

    /// <summary>The funnel in order (Lost is not in it).</summary>
    public static readonly string[] Funnel = { Enquiry, Talking, DemoBooked, DemoDone, Onboarding, Live, Paying };

    /// <summary>Every stage a lead can be in.</summary>
    public static readonly string[] All = { Enquiry, Talking, DemoBooked, DemoDone, Onboarding, Live, Paying, Lost };

    public static readonly string[] LostReasons = { "Not a fit", "Price", "Chose another system", "No reply", "Timing", "Other" };

    /// <summary>The stage name as stored now, from a new or an old name in any case; null when it is not a stage.</summary>
    public static string? Normalize(string? stage)
    {
        var s = stage?.Trim().ToLowerInvariant();
        return s switch
        {
            null or "" => null,
            "enquiry" or "inquiry" or "new" => Enquiry,
            "talking" or "contacted" => Talking,
            "demo booked" or "demo scheduled" or "demo-booked" => DemoBooked,
            "demo done" or "negotiation" or "demo-done" => DemoDone,
            "onboarding" or "closed won" or "won" => Onboarding,
            "live" => Live,
            "paying" or "customer" => Paying,
            "lost" or "closed lost" => Lost,
            _ => null,
        };
    }

    /// <summary>Position in the funnel (Enquiry 0 … Paying 6); -1 for Lost or anything unknown.</summary>
    public static int Index(string? stage) => Array.IndexOf(Funnel, Normalize(stage));

    /// <summary>True when <paramref name="stage"/> has reached <paramref name="target"/> or gone past it (Lost never has).</summary>
    public static bool Reached(string? stage, string target)
    {
        var i = Index(stage);
        return i >= 0 && i >= Index(target);
    }

    /// <summary>Won: set up as a customer, Onboarding or later.</summary>
    public static bool IsWon(string? stage) => Reached(stage, Onboarding);
    /// <summary>For the 1,000-doctor drive: booked a demo or later.</summary>
    public static bool IsDemo(string? stage) => Reached(stage, DemoBooked);
    /// <summary>For the 1,000-doctor drive: live or paying.</summary>
    public static bool IsLive(string? stage) => Reached(stage, Live);
    public static bool IsLost(string? stage) => Normalize(stage) == Lost;
    /// <summary>Still being worked: in the funnel and not yet Paying.</summary>
    public static bool IsOpen(string? stage) => Index(stage) is >= 0 and < 6;

    /// <summary>A move the CMS may make by itself: only forward, never out of Lost.</summary>
    public static bool IsForward(string? from, string to) => Index(from) >= 0 && Index(to) > Index(from);
}
