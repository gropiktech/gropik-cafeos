namespace Gropik.Core;

/// <summary>
/// Money is always whole minor units (paise, cents): 1000 = 10.00. Nothing here knows a currency or a price list:
/// prices come from the plans you create, or are typed in for a custom timer.
/// </summary>
public static class SessionPricing
{
    /// <summary>Open (count-up) timers: rate per hour, charged per started minute, never less than the plan's minimum minutes.</summary>
    public static long OpenCharge(long ratePerHourMinor, TimeSpan elapsed, int minMinutes)
    {
        if (ratePerHourMinor <= 0) return 0;
        var minutes = Math.Max(minMinutes, (long)Math.Ceiling(Math.Max(0, elapsed.TotalMinutes)));
        return (minutes * ratePerHourMinor + 30) / 60;        // rounded to the nearest minor unit
    }

    /// <summary>What the customer owes right now: everything bought (start plan, extensions) plus the running charge of an open timer.</summary>
    public static long Amount(SessionRecord s, SessionSnapshot snap)
    {
        var total = s.Ledger.Sum(l => l.AmountMinor);
        if (s.Mode == SessionMode.Open) total += OpenCharge(s.RatePerHourMinor, snap.Elapsed, s.MinMinutes);
        return total;
    }
}
