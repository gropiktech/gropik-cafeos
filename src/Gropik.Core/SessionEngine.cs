namespace Gropik.Core;

/// <summary>Pure, deterministic session math. No clock, no I/O: callers pass "now".</summary>
public static class SessionEngine
{
    public static SessionSnapshot Evaluate(SessionRecord s, DateTimeOffset now)
    {
        var stop = s.EndedAt ?? now;
        if (stop < s.StartedAt) stop = s.StartedAt;

        // Pauses can overlap (a manual pause during a power interruption): merged so no time is counted twice.
        var paused = TimeSpan.Zero;
        foreach (var (f, t) in MergePauses(s, stop)) paused += t - f;

        var elapsed = stop - s.StartedAt - paused;
        if (elapsed < TimeSpan.Zero) elapsed = TimeSpan.Zero;

        var isPaused = s.EndedAt is null && s.Pauses.Any(p => p.To is null);

        if (s.Mode == SessionMode.Open)
        {
            var ph = s.EndedAt is not null ? SessionPhase.Ended : isPaused ? SessionPhase.Paused : SessionPhase.Active;
            return new SessionSnapshot(s.Id, ph, elapsed, null, null, null);
        }

        var grace = TimeSpan.FromMinutes(s.GraceMinutes);
        var allotted = TimeSpan.FromMinutes(s.Ledger.Sum(l => l.Minutes));
        var remaining = allotted - elapsed;

        SessionPhase phase;
        if (s.EndedAt is not null) phase = SessionPhase.Ended;
        else if (isPaused) phase = SessionPhase.Paused;
        else if (remaining > TimeSpan.Zero) phase = SessionPhase.Active;
        else if (remaining > -grace) phase = SessionPhase.Grace;
        else phase = SessionPhase.Expired;

        DateTimeOffset? activeEnds = (s.EndedAt is null && !isPaused) ? now + remaining : null;
        DateTimeOffset? graceEnds = activeEnds is null ? null : activeEnds + grace;
        return new SessionSnapshot(s.Id, phase, elapsed, remaining, activeEnds, graceEnds);
    }

    /// <summary>Pause spans clipped to [StartedAt, stop], sorted, with overlaps merged.</summary>
    public static List<(DateTimeOffset from, DateTimeOffset to)> MergePauses(SessionRecord s, DateTimeOffset stop)
    {
        var spans = new List<(DateTimeOffset from, DateTimeOffset to)>();
        foreach (var p in s.Pauses)
        {
            var from = p.From < s.StartedAt ? s.StartedAt : p.From;
            var to = p.To ?? stop;
            if (to > stop) to = stop;
            if (to > from) spans.Add((from, to));
        }
        spans.Sort((a, b) => a.from.CompareTo(b.from));
        var merged = new List<(DateTimeOffset from, DateTimeOffset to)>();
        foreach (var sp in spans)
        {
            if (merged.Count > 0 && sp.from <= merged[^1].to) { if (sp.to > merged[^1].to) merged[^1] = (merged[^1].from, sp.to); }
            else merged.Add(sp);
        }
        return merged;
    }

    /// <summary>The stretches when the PC was actually in use (start to stop, minus pauses).</summary>
    public static List<(DateTimeOffset from, DateTimeOffset to)> ActiveSpans(SessionRecord s, DateTimeOffset stop)
    {
        var result = new List<(DateTimeOffset from, DateTimeOffset to)>();
        var cursor = s.StartedAt;
        foreach (var (f, t) in MergePauses(s, stop))
        {
            if (f > cursor) result.Add((cursor, f));
            if (t > cursor) cursor = t;
        }
        if (stop > cursor) result.Add((cursor, stop));
        return result;
    }
}
