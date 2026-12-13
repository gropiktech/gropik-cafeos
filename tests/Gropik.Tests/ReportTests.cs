using Gropik.Core;
using Xunit;

public class ReportTests
{
    // Café in UTC+5:30. 2026-12-05 is a Saturday.
    static readonly TimeZoneInfo Tz = TimeZoneInfo.CreateCustomTimeZone("Cafe", TimeSpan.FromHours(5.5), "Cafe", "Cafe");
    static DateTimeOffset Local(int day, int hour, int min = 0) => new(2026, 12, day, hour, min, 0, TimeSpan.FromHours(5.5));
    static readonly DateTimeOffset Now = Local(5, 23, 59);

    static ReportSession Timed(long id, string pc, string staff, string? plan, long amount, DateTimeOffset start, int minutes, params PauseSpan[] pauses) =>
        new(new SessionRecord(id, id, SessionMode.Countdown, start, 2, start.AddMinutes(minutes + pauses.Sum(p => ((p.To ?? start) - p.From).TotalMinutes)), "ended",
            new[] { new LedgerEntry(LedgerKind.Purchased, minutes, start, plan, amount) }, pauses, plan), pc, staff, amount);

    static ReportResult Build(IReadOnlyList<ReportSession> cur, IReadOnlyList<ReportSession>? prev = null, string[]? resets = null, string[]? pcs = null, int fromDay = 5, int toDay = 5) =>
        ReportBuilder.Build(cur, prev ?? Array.Empty<ReportSession>(), resets ?? Array.Empty<string>(), pcs ?? new[] { "PC-01", "PC-02", "PC-03" },
            new DateOnly(2026, 12, fromDay), new DateOnly(2026, 12, toDay), Tz, Now);

    [Fact] public void Totals_average_and_revenue_per_pc_hour()
    {
        var r = Build(new[] { Timed(1, "PC-01", "Anita", "1 Hour", 1000, Local(5, 10), 60), Timed(2, "PC-02", "Ravi", null, 500, Local(5, 11), 30) });
        Assert.Equal(1500, r.Current.RevenueMinor); Assert.Equal(2, r.Current.Sessions);
        Assert.Equal(750, r.Current.AvgPerSessionMinor);
        Assert.Equal(90, r.Current.PlayMinutes);
        Assert.Equal(1000, r.Current.PerPcHourMinor);                  // 1500 over 1.5 hours
    }

    [Fact] public void Breakdown_by_plan_pc_and_staff()
    {
        var r = Build(new[] { Timed(1, "PC-01", "Anita", "1 Hour", 1000, Local(5, 10), 60), Timed(2, "PC-01", "Anita", "1 Hour", 1000, Local(5, 12), 60), Timed(3, "PC-02", "Ravi", null, 300, Local(5, 13), 20) },
            resets: new[] { "Ravi", "Ravi" });
        Assert.Equal("1 Hour", r.ByPlan[0].Name); Assert.Equal(2000, r.ByPlan[0].RevenueMinor); Assert.Equal("Custom", r.ByPlan[1].Name);
        Assert.Equal("PC-01", r.ByPc[0].Name); Assert.Equal(2, r.ByPc[0].Sessions);
        Assert.Equal(2000, r.ByStaff.First(s => s.Name == "Anita").RevenueMinor);
        Assert.Equal(2, r.ByStaff.First(s => s.Name == "Ravi").Resets); Assert.Equal(2, r.Resets);
    }

    [Fact] public void A_session_counts_on_the_local_day_it_started_not_the_utc_day()
    {
        // 23:30 on the 5th local time is 18:00 UTC on the 5th; 00:30 on the 6th local is 19:00 UTC on the 5th. Local days must win.
        var r = Build(new[] { Timed(1, "PC-01", "A", null, 100, Local(5, 23, 30), 10), Timed(2, "PC-01", "A", null, 200, Local(6, 0, 30), 10) }, fromDay: 5, toDay: 6);
        Assert.Equal(new[] { 100L, 200L }, r.Series.Select(b => b.RevenueMinor).ToArray());
        Assert.Equal(new[] { "5 Dec", "6 Dec" }, r.Series.Select(b => b.Label).ToArray());
    }

    [Fact] public void Single_day_is_hourly_and_empty_hours_are_zero()
    {
        var r = Build(new[] { Timed(1, "PC-01", "A", null, 100, Local(5, 10), 60) });
        Assert.Equal("hour", r.Granularity); Assert.Equal(24, r.Series.Count);
        Assert.Equal(100, r.Series[10].RevenueMinor); Assert.Equal(0, r.Series[11].RevenueMinor);
    }

    [Fact] public void Busy_minutes_are_spread_over_the_hours_the_pc_was_really_used()
    {
        // 10:30 to 12:00 = 30 min in hour 10, 60 min in hour 11. A 15 minute pause at 10:45 is not "busy".
        var r = Build(new[] { Timed(1, "PC-01", "A", null, 100, Local(5, 10, 30), 90, new PauseSpan(Local(5, 10, 45), Local(5, 11), "x")) });
        Assert.Equal(15, r.ByHour[10].BusyMinutes);                      // 10:30-10:45
        Assert.Equal(75, r.ByHour[11].BusyMinutes + r.ByHour[12].BusyMinutes);   // 11:00-12:15 (90 minutes of use in total)
        Assert.Equal(1, r.ByHour[10].Sessions);
    }

    [Fact] public void Weekday_and_idle_pcs()
    {
        var r = Build(new[] { Timed(1, "PC-01", "A", null, 100, Local(5, 10), 10) });
        Assert.Equal(1, r.ByWeekday[(int)DayOfWeek.Saturday].Sessions);
        Assert.Equal(new[] { "PC-02", "PC-03" }, r.IdlePcs.ToArray());
    }

    [Fact] public void Running_sessions_are_counted_and_flagged()
    {
        var open = new ReportSession(new SessionRecord(9, 9, SessionMode.Open, Local(5, 20), 0, null, null, Array.Empty<LedgerEntry>(), Array.Empty<PauseSpan>(), "Open timer", 1200), "PC-03", "Anita", 400);
        var r = Build(new[] { open });
        Assert.Equal(1, r.Current.RunningSessions); Assert.Equal(400, r.Current.RunningMinor);
    }

    [Fact] public void Extensions_free_sessions_and_previous_period()
    {
        var ext = new ReportSession(new SessionRecord(1, 1, SessionMode.Countdown, Local(5, 10), 2, Local(5, 12), "ended",
            new[] { new LedgerEntry(LedgerKind.Purchased, 60, Local(5, 10), "1 Hour", 1000), new LedgerEntry(LedgerKind.Extension, 30, Local(5, 10, 40), "30 min", 600) }, Array.Empty<PauseSpan>(), "1 Hour"), "PC-01", "A", 1600);
        var free = Timed(2, "PC-02", "A", null, 0, Local(5, 13), 10);
        var before = Timed(3, "PC-01", "A", "1 Hour", 700, Local(4, 10), 60);
        var r = Build(new[] { ext, free }, new[] { before }, fromDay: 5, toDay: 5);
        Assert.Equal(600, r.Current.ExtensionsMinor); Assert.Equal(1, r.Current.ExtensionCount); Assert.Equal(1, r.Current.FreeSessions);
        Assert.Equal(1600, r.Current.RevenueMinor); Assert.Equal(700, r.Previous.RevenueMinor);
    }

    [Fact] public void Long_ranges_group_by_week_starting_monday()
    {
        var r = ReportBuilder.Build(new[] { Timed(1, "PC-01", "A", null, 100, Local(5, 10), 10) }, Array.Empty<ReportSession>(), Array.Empty<string>(), new[] { "PC-01" },
            new DateOnly(2026, 9, 1), new DateOnly(2026, 12, 7), Tz, Now);                                  // 98 days
        Assert.Equal("week", r.Granularity);
        Assert.All(r.Series, b => Assert.StartsWith("Week of", b.Label));
        Assert.Equal(100, r.Series.Sum(b => b.RevenueMinor));
    }

    [Fact] public void Empty_period_gives_zeros_not_errors()
    {
        var r = Build(Array.Empty<ReportSession>());
        Assert.Equal(0, r.Current.RevenueMinor); Assert.Equal(0, r.Current.AvgPerSessionMinor); Assert.Equal(0, r.Current.PerPcHourMinor);
        Assert.Equal(3, r.IdlePcs.Count);
    }
}
