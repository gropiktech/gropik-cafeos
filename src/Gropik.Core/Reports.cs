using System.Globalization;

namespace Gropik.Core;

/// <summary>One session as the report sees it. AmountMinor is the final amount, or what is owed so far if it is still running.</summary>
public sealed record ReportSession(SessionRecord Rec, string PcName, string StaffName, long AmountMinor);

public sealed record Totals(long RevenueMinor, int Sessions, double PlayMinutes, long AvgPerSessionMinor, long PerPcHourMinor,
    long ExtensionsMinor, int ExtensionCount, int RunningSessions, long RunningMinor, int FreeSessions);
public sealed record Bucket(string Key, string Label, long RevenueMinor, int Sessions);
public sealed record Slice(string Name, int Sessions, long RevenueMinor, double PlayMinutes);
public sealed record StaffSlice(string Name, int Sessions, long RevenueMinor, int Resets);
public sealed record HourBin(int Hour, int Sessions, long RevenueMinor, double BusyMinutes);
public sealed record DayBin(int Weekday, int Sessions, long RevenueMinor);
public sealed record ReportResult(string From, string To, int Days, string Granularity, Totals Current, Totals Previous,
    List<Bucket> Series, List<Slice> ByPlan, List<Slice> ByPc, List<StaffSlice> ByStaff, List<HourBin> ByHour, List<DayBin> ByWeekday,
    List<string> IdlePcs, int Resets);

/// <summary>
/// Turns sessions into analytics. Pure: no database, no clock (the caller passes "now" and the time zone).
/// Every figure is attributed to the day and hour the session STARTED, in the café's local time zone, so a session that runs past
/// midnight counts once, on the day it began. Amounts are whole minor units (paise, cents).
/// </summary>
public static class ReportBuilder
{
    public static ReportResult Build(IReadOnlyList<ReportSession> current, IReadOnlyList<ReportSession> previous, IReadOnlyList<string> resetStaff,
        IReadOnlyList<string> allPcs, DateOnly from, DateOnly to, TimeZoneInfo tz, DateTimeOffset now)
    {
        var days = to.DayNumber - from.DayNumber + 1;
        var gran = days == 1 ? "hour" : days <= 92 ? "day" : "week";
        DateTimeOffset Local(DateTimeOffset t) => TimeZoneInfo.ConvertTime(t, tz);
        string PlanOf(ReportSession s) => string.IsNullOrWhiteSpace(s.Rec.PlanName) ? "Custom" : s.Rec.PlanName!;

        // ---- series (always every bucket, so empty days show as zero)
        var keys = new List<string>(); var labels = new Dictionary<string, string>();
        void AddKey(string k, string l) { keys.Add(k); labels[k] = l; }
        string KeyOf(DateTimeOffset local)
        {
            if (gran == "hour") return local.Hour.ToString("00");
            var d = DateOnly.FromDateTime(local.DateTime);
            if (gran == "week") d = d.AddDays(-(((int)d.DayOfWeek + 6) % 7));      // Monday of that week
            return d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }
        if (gran == "hour") for (var h = 0; h < 24; h++) AddKey(h.ToString("00"), h.ToString("00"));
        else if (gran == "day") for (var i = 0; i < days; i++) { var d = from.AddDays(i); AddKey(d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), d.ToString("d MMM", CultureInfo.InvariantCulture)); }
        else
        {
            var d = from.AddDays(-(((int)from.DayOfWeek + 6) % 7));
            for (; d <= to; d = d.AddDays(7)) AddKey(d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), "Week of " + d.ToString("d MMM", CultureInfo.InvariantCulture));
        }
        var rev = keys.ToDictionary(k => k, _ => 0L); var cnt = keys.ToDictionary(k => k, _ => 0);
        foreach (var s in current)
        {
            var k = KeyOf(Local(s.Rec.StartedAt));
            if (rev.ContainsKey(k)) { rev[k] += s.AmountMinor; cnt[k]++; }
        }
        var series = keys.Select(k => new Bucket(k, labels[k], rev[k], cnt[k])).ToList();

        // ---- breakdowns
        var byPlan = current.GroupBy(PlanOf).Select(g => new Slice(g.Key, g.Count(), g.Sum(x => x.AmountMinor), g.Sum(x => PlayMinutes(x, now)))).OrderByDescending(x => x.RevenueMinor).ThenBy(x => x.Name).ToList();
        var byPc = current.GroupBy(x => x.PcName).Select(g => new Slice(g.Key, g.Count(), g.Sum(x => x.AmountMinor), g.Sum(x => PlayMinutes(x, now)))).OrderByDescending(x => x.RevenueMinor).ThenBy(x => x.Name).ToList();
        var staffNames = current.Select(x => x.StaffName).Concat(resetStaff).Distinct();
        var byStaff = staffNames.Select(n => new StaffSlice(n, current.Count(x => x.StaffName == n), current.Where(x => x.StaffName == n).Sum(x => x.AmountMinor), resetStaff.Count(r => r == n)))
            .OrderByDescending(x => x.RevenueMinor).ThenBy(x => x.Name).ToList();

        // ---- hour of day and weekday
        var hourSessions = new int[24]; var hourRevenue = new long[24]; var busy = new double[24];
        var daySessions = new int[7]; var dayRevenue = new long[7];
        foreach (var s in current)
        {
            var l = Local(s.Rec.StartedAt);
            hourSessions[l.Hour]++; hourRevenue[l.Hour] += s.AmountMinor;
            daySessions[(int)l.DayOfWeek]++; dayRevenue[(int)l.DayOfWeek] += s.AmountMinor;
            foreach (var (f, t) in SessionEngine.ActiveSpans(s.Rec, s.Rec.EndedAt ?? now))
                for (var c = f; c < t;)                                    // walk minute by minute so each minute lands in the right local hour
                {
                    var next = c.AddMinutes(1) < t ? c.AddMinutes(1) : t;
                    busy[Local(c).Hour] += (next - c).TotalMinutes; c = next;
                }
        }
        var byHour = Enumerable.Range(0, 24).Select(h => new HourBin(h, hourSessions[h], hourRevenue[h], Math.Round(busy[h], 1))).ToList();
        var byDay = Enumerable.Range(0, 7).Select(d => new DayBin(d, daySessions[d], dayRevenue[d])).ToList();

        var used = current.Select(x => x.PcName).ToHashSet();
        var idle = allPcs.Where(p => !used.Contains(p)).OrderBy(p => p).ToList();

        return new ReportResult(from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), days, gran,
            TotalsOf(current, now), TotalsOf(previous, now), series, byPlan, byPc, byStaff, byHour, byDay, idle, resetStaff.Count);
    }

    static double PlayMinutes(ReportSession s, DateTimeOffset now) => SessionEngine.Evaluate(s.Rec, s.Rec.EndedAt ?? now).Elapsed.TotalMinutes;

    public static Totals TotalsOf(IReadOnlyList<ReportSession> list, DateTimeOffset now)
    {
        var revenue = list.Sum(x => x.AmountMinor);
        var play = list.Sum(x => PlayMinutes(x, now));
        var ext = list.SelectMany(x => x.Rec.Ledger).Where(l => l.Kind == LedgerKind.Extension).ToList();
        var running = list.Where(x => x.Rec.EndedAt is null).ToList();
        return new Totals(revenue, list.Count, Math.Round(play, 1),
            list.Count > 0 ? (long)Math.Round((double)revenue / list.Count) : 0,
            play > 0 ? (long)Math.Round(revenue * 60.0 / play) : 0,
            ext.Sum(l => l.AmountMinor), ext.Count, running.Count, running.Sum(x => x.AmountMinor), list.Count(x => x.AmountMinor == 0));
    }
}
