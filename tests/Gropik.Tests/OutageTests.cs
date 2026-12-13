using Gropik.Core;
using Xunit;

public class OutageTests
{
    static readonly DateTimeOffset T0 = new(2026, 12, 5, 10, 0, 0, TimeSpan.Zero);
    static SessionRecord Rec(int minutes, params PauseSpan[] pauses) =>
        new(1, 1, SessionMode.Countdown, T0, 2, null, null, new[] { new LedgerEntry(LedgerKind.Purchased, minutes, T0) }, pauses);

    // ---- the credit rules
    [Fact] public void Restarted_pc_gets_the_whole_gap_back() =>
        Assert.Equal(TimeSpan.FromMinutes(10), OutageCredit.Gap(T0, T0.AddMinutes(10), runChanged: true, sleptSeconds: 0));

    [Fact] public void Network_or_server_outage_with_the_pc_running_credits_nothing() =>
        Assert.Equal(TimeSpan.Zero, OutageCredit.Gap(T0, T0.AddMinutes(10), runChanged: false, sleptSeconds: 0));

    [Fact] public void Sleep_credits_the_slept_time() =>
        Assert.Equal(TimeSpan.FromSeconds(300), OutageCredit.Gap(T0, T0.AddMinutes(6), runChanged: false, sleptSeconds: 300));

    [Fact] public void Sleep_credit_can_never_exceed_the_real_gap() =>
        Assert.Equal(TimeSpan.FromSeconds(75), OutageCredit.Gap(T0, T0.AddSeconds(60), runChanged: false, sleptSeconds: 100000));

    [Fact] public void Tiny_sleep_and_unknown_heartbeat_credit_nothing()
    {
        Assert.Equal(TimeSpan.Zero, OutageCredit.Gap(T0, T0.AddMinutes(1), false, 3));
        Assert.Equal(TimeSpan.Zero, OutageCredit.Gap(null, T0, true, 0));
        Assert.Equal(TimeSpan.Zero, OutageCredit.Gap(T0.AddMinutes(5), T0, true, 0));
    }

    [Theory] [InlineData(30, true, 120, true)] [InlineData(121, true, 120, false)] [InlineData(30, false, 120, false)]
    public void Auto_resume_policy(int gapMinutes, bool enabled, int max, bool expected) =>
        Assert.Equal(expected, OutageCredit.AutoResume(TimeSpan.FromMinutes(gapMinutes), enabled, max));

    // ---- the effect on a session
    [Fact] public void Credited_gap_gives_the_time_back()
    {
        // 60 minute session, PC died at minute 20 and came back at minute 50: 30 minutes not charged.
        var s = SessionEngine.Evaluate(Rec(60, new PauseSpan(T0.AddMinutes(20), T0.AddMinutes(50), "power_interruption")), T0.AddMinutes(50));
        Assert.Equal(SessionPhase.Active, s.Phase);
        Assert.Equal(TimeSpan.FromMinutes(40), s.Remaining);
    }

    [Fact] public void Open_interruption_keeps_the_session_paused_until_staff_resume()
    {
        var s = SessionEngine.Evaluate(Rec(60, new PauseSpan(T0.AddMinutes(20), null, "power_interruption")), T0.AddHours(5));
        Assert.Equal(SessionPhase.Paused, s.Phase);
        Assert.Equal(TimeSpan.FromMinutes(40), s.Remaining);
    }

    [Fact] public void Overlapping_pauses_are_not_counted_twice()
    {
        // Paused 10-30, 20-40 and 15-25 overlap: together they cover 10-40 = 30 minutes, not 20+20+10.
        var s = SessionEngine.Evaluate(Rec(60,
            new PauseSpan(T0.AddMinutes(10), T0.AddMinutes(30)),
            new PauseSpan(T0.AddMinutes(20), T0.AddMinutes(40), "power_interruption"),
            new PauseSpan(T0.AddMinutes(15), T0.AddMinutes(25))), T0.AddMinutes(50));
        Assert.Equal(TimeSpan.FromMinutes(20), s.Elapsed);          // 50 minutes on the wall clock minus 30 paused
        Assert.Equal(TimeSpan.FromMinutes(40), s.Remaining);
    }
}
