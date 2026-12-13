namespace Gropik.Core;

/// <summary>
/// "Resume where it stopped." When a PC comes back after losing power, restarting or sleeping, the time it was down is
/// not charged: the gap is turned into a pause. Pure functions so the rules can be tested without a PC.
/// </summary>
public static class OutageCredit
{
    /// <summary>
    /// How much time to give back. lastHeartbeat is the server's record of when it last heard from the PC.
    /// runChanged: the agent started again (power loss, reset, restart, crash). sleptSeconds: sleep/hibernate the agent measured itself.
    /// Without either, the PC was running and the customer could use it, so nothing is credited (that is a plain network or server outage).
    /// </summary>
    public static TimeSpan Gap(DateTimeOffset? lastHeartbeat, DateTimeOffset now, bool runChanged, int sleptSeconds)
    {
        if (lastHeartbeat is not { } hb) return TimeSpan.Zero;
        var sinceHeartbeat = now - hb;
        if (sinceHeartbeat <= TimeSpan.Zero) return TimeSpan.Zero;
        if (runChanged) return sinceHeartbeat;
        if (sleptSeconds > 5) return TimeSpan.FromSeconds(Math.Min(sleptSeconds, sinceHeartbeat.TotalSeconds + 15));   // never more than the real gap
        return TimeSpan.Zero;
    }

    public static bool AutoResume(TimeSpan gap, bool enabled, int maxMinutes) => enabled && gap <= TimeSpan.FromMinutes(maxMinutes);
}
