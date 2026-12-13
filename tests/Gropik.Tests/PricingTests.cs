using Gropik.Core;
using Xunit;

public class PricingTests
{
    static readonly DateTimeOffset T0 = new(2026, 12, 5, 10, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(1000, 0, 0, 0)]          // started, nothing elapsed, no minimum: nothing yet
    [InlineData(1000, 1, 0, 17)]         // 1 started minute of 10.00/hour = 0.17 (rounded)
    [InlineData(1000, 60, 0, 1000)]      // exactly one hour
    [InlineData(1000, 61, 0, 1017)]      // 61st minute started
    [InlineData(1000, 5, 15, 250)]       // minimum 15 minutes
    [InlineData(0, 120, 0, 0)]           // timer only, no rate
    public void Open_timer_charge(long rate, int minutes, int min, long expected) =>
        Assert.Equal(expected, SessionPricing.OpenCharge(rate, TimeSpan.FromMinutes(minutes), min));

    [Fact] public void Partial_minute_counts_as_a_started_minute() =>
        Assert.Equal(33, SessionPricing.OpenCharge(1000, TimeSpan.FromSeconds(61), 0));    // 2 started minutes = 33.33, rounded

    [Fact] public void Timed_session_amount_is_plan_price_plus_extensions()
    {
        var rec = new SessionRecord(1, 1, SessionMode.Countdown, T0, 2, null, null,
            new[] { new LedgerEntry(LedgerKind.Purchased, 60, T0, "1 Hour", 1000), new LedgerEntry(LedgerKind.Free, 5, T0, "free time"), new LedgerEntry(LedgerKind.Extension, 30, T0, "30 min", 600) },
            Array.Empty<PauseSpan>(), "1 Hour");
        Assert.Equal(1600, SessionPricing.Amount(rec, SessionEngine.Evaluate(rec, T0.AddMinutes(10))));
    }

    [Fact] public void Open_session_amount_follows_the_clock_and_a_reset_starts_it_over()
    {
        var open = new SessionRecord(1, 1, SessionMode.Open, T0, 0, null, null, Array.Empty<LedgerEntry>(), Array.Empty<PauseSpan>(), "Open", 1200, 0);
        Assert.Equal(1200, SessionPricing.Amount(open, SessionEngine.Evaluate(open, T0.AddMinutes(60))));
        // Reset = a pause covering [start, now]: elapsed goes back to zero and counts again from there.
        var reset = open with { Pauses = new[] { new PauseSpan(T0, T0.AddMinutes(60), "reset") } };
        Assert.Equal(0, SessionPricing.Amount(reset, SessionEngine.Evaluate(reset, T0.AddMinutes(60))));
        Assert.Equal(200, SessionPricing.Amount(reset, SessionEngine.Evaluate(reset, T0.AddMinutes(70))));   // 10 minutes after the reset
    }

    [Fact] public void Reset_restores_the_full_time_sold()
    {
        var rec = new SessionRecord(1, 1, SessionMode.Countdown, T0, 2, null, null,
            new[] { new LedgerEntry(LedgerKind.Purchased, 60, T0) }, new[] { new PauseSpan(T0, T0.AddMinutes(45), "reset") });
        var s = SessionEngine.Evaluate(rec, T0.AddMinutes(45));
        Assert.Equal(SessionPhase.Active, s.Phase); Assert.Equal(TimeSpan.FromMinutes(60), s.Remaining);
        Assert.Equal(TimeSpan.FromMinutes(50), SessionEngine.Evaluate(rec, T0.AddMinutes(55)).Remaining);
    }
}
