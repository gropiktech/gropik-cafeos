using Gropik.Core;
using Xunit;

public class UiStateTests
{
    static readonly DateTimeOffset T = new(2026, 12, 5, 10, 0, 0, TimeSpan.Zero);
    static SessionSync Countdown(int activeMin, int graceMin = 2, int warn = 5, SessionPhase ph = SessionPhase.Active, long? rem = null) =>
        new(1, ph, SessionMode.Countdown, T.AddMinutes(activeMin), T.AddMinutes(activeMin + graceMin), T, 0, rem, warn);

    [Fact] public void Active_shows_seconds_left_no_warning()
    {
        var u = UiStateBuilder.Build(Countdown(30), T, false, "PC-01");
        Assert.Equal(UiPhase.Active, u.Phase); Assert.Equal(1800, u.SecondsLeft); Assert.False(u.Warning); Assert.False(u.Locked);
    }
    [Fact] public void Warning_when_inside_warn_window() =>
        Assert.True(UiStateBuilder.Build(Countdown(30), T.AddMinutes(26), false, "PC-01").Warning);
    [Fact] public void Grace_counts_down_to_lock()
    {
        var u = UiStateBuilder.Build(Countdown(30), T.AddMinutes(31), false, "PC-01");
        Assert.Equal(UiPhase.Grace, u.Phase); Assert.Equal(60, u.SecondsLeft);
    }
    [Fact] public void Expired_after_grace() =>
        Assert.Equal(UiPhase.Expired, UiStateBuilder.Build(Countdown(30), T.AddMinutes(33), false, "PC-01").Phase);
    [Fact] public void Paused_freezes_on_remaining_seconds()
    {
        var s = new SessionSync(1, SessionPhase.Paused, SessionMode.Countdown, null, null, T, 600, 3000, 5);
        var u = UiStateBuilder.Build(s, T.AddHours(1), true, "PC-01");
        Assert.Equal(UiPhase.Paused, u.Phase); Assert.Equal(3000, u.SecondsLeft); Assert.True(u.Locked);
    }
    [Fact] public void Open_mode_elapsed_keeps_growing()
    {
        var s = new SessionSync(1, SessionPhase.Active, SessionMode.Open, null, null, T, 120, null, 5);
        Assert.Equal(180, UiStateBuilder.Build(s, T.AddSeconds(60), false, "PC-01").ElapsedSeconds);
    }
    [Fact] public void No_session_gives_none_and_keeps_lock_flag()
    {
        var u = UiStateBuilder.Build(new SessionSync(null, null, null, null, null, T), T, true, "PC-01");
        Assert.Equal(UiPhase.None, u.Phase); Assert.True(u.Locked);
    }
    [Fact] public void Pipe_message_roundtrips_with_string_enums()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(new PipeMsg("state", UiStateBuilder.Build(Countdown(30), T, false, "PC-01"), null), PipeJson.Options);
        Assert.Contains("\"Active\"", json);
        var back = System.Text.Json.JsonSerializer.Deserialize<PipeMsg>(json, PipeJson.Options)!;
        Assert.Equal(UiPhase.Active, back.State!.Phase);
    }
}

public class MaintenanceCoreTests
{
    static readonly DateTimeOffset T = new(2026, 12, 5, 10, 0, 0, TimeSpan.Zero);

    [Fact] public void Maintenance_phase_counts_down_to_relock()
    {
        var s = new SessionSync(null, null, null, null, null, T, MaintenanceEndsAt: T.AddMinutes(30));
        var u = UiStateBuilder.Build(s, T.AddMinutes(10), false, "PC-01");
        Assert.Equal(UiPhase.Maintenance, u.Phase); Assert.Equal(1200, u.SecondsLeft);
    }
    [Fact] public void Expired_maintenance_is_ignored()
    {
        var s = new SessionSync(null, null, null, null, null, T, MaintenanceEndsAt: T.AddMinutes(30));
        Assert.Equal(UiPhase.None, UiStateBuilder.Build(s, T.AddMinutes(31), true, "PC-01").Phase);
    }
    [Theory] [InlineData("483920", true)] [InlineData("12345", false)] [InlineData("123456", false)] [InlineData("654321", false)]
    [InlineData("111111", false)] [InlineData("48392a", false)] [InlineData("1234567890123", false)] [InlineData("", false)]
    public void Pin_rules(string pin, bool ok) => Assert.Equal(ok, PinRules.IsValid(pin, 6));
    [Fact] public void Pin_null_is_invalid() => Assert.False(PinRules.IsValid(null, 6));
    [Fact] public void Pin_minimum_is_never_below_four() => Assert.True(PinRules.IsValid("4839", 1));
}
