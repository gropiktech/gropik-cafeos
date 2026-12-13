using Gropik.Core;
using Xunit;

public class SessionEngineTests
{
    static readonly DateTimeOffset T0 = new(2026, 12, 5, 10, 0, 0, TimeSpan.Zero);

    static SessionRecord Make(int paid, int free = 0, int grace = 2, SessionMode mode = SessionMode.Countdown,
        PauseSpan[]? pauses = null, int extra = 0, DateTimeOffset? ended = null)
    {
        var l = new List<LedgerEntry>();
        if (paid > 0) l.Add(new(LedgerKind.Purchased, paid, T0));
        if (free > 0) l.Add(new(LedgerKind.Free, free, T0));
        if (extra != 0) l.Add(new(LedgerKind.Extension, extra, T0));
        return new SessionRecord(1, 1, mode, T0, grace, ended, null, l, pauses ?? Array.Empty<PauseSpan>());
    }

    [Fact] public void Active_has_remaining_and_end_times()
    {
        var s = SessionEngine.Evaluate(Make(60), T0.AddMinutes(10));
        Assert.Equal(SessionPhase.Active, s.Phase);
        Assert.Equal(TimeSpan.FromMinutes(50), s.Remaining);
        Assert.Equal(T0.AddMinutes(60), s.ActiveEndsAt);
        Assert.Equal(T0.AddMinutes(62), s.GraceEndsAt);
    }

    [Fact] public void Free_time_adds_to_total() =>
        Assert.Equal(TimeSpan.FromMinutes(65), SessionEngine.Evaluate(Make(60, free: 5), T0).Remaining);

    [Fact] public void Grace_starts_when_time_runs_out() =>
        Assert.Equal(SessionPhase.Grace, SessionEngine.Evaluate(Make(60), T0.AddMinutes(61)).Phase);

    [Fact] public void Expired_after_grace() =>
        Assert.Equal(SessionPhase.Expired, SessionEngine.Evaluate(Make(60), T0.AddMinutes(62)).Phase);

    [Fact] public void Zero_grace_expires_immediately() =>
        Assert.Equal(SessionPhase.Expired, SessionEngine.Evaluate(Make(60, grace: 0), T0.AddMinutes(60)).Phase);

    [Fact] public void Pause_stops_the_clock()
    {
        var p = new[] { new PauseSpan(T0.AddMinutes(10), null) };
        var s = SessionEngine.Evaluate(Make(60, pauses: p), T0.AddMinutes(40));
        Assert.Equal(SessionPhase.Paused, s.Phase);
        Assert.Equal(TimeSpan.FromMinutes(50), s.Remaining);
        Assert.Null(s.ActiveEndsAt);
    }

    [Fact] public void Resume_continues_where_it_stopped()
    {
        var p = new[] { new PauseSpan(T0.AddMinutes(10), T0.AddMinutes(40)) };
        var s = SessionEngine.Evaluate(Make(60, pauses: p), T0.AddMinutes(45));
        Assert.Equal(SessionPhase.Active, s.Phase);
        Assert.Equal(TimeSpan.FromMinutes(45), s.Remaining);
    }

    [Fact] public void Extension_during_grace_returns_to_active()
    {
        var s = SessionEngine.Evaluate(Make(60, extra: 30), T0.AddMinutes(61));
        Assert.Equal(SessionPhase.Active, s.Phase);
        Assert.Equal(TimeSpan.FromMinutes(29), s.Remaining);
    }

    [Fact] public void Ended_session_is_frozen_at_end_time()
    {
        var s = SessionEngine.Evaluate(Make(60, ended: T0.AddMinutes(20)), T0.AddMinutes(500));
        Assert.Equal(SessionPhase.Ended, s.Phase);
        Assert.Equal(TimeSpan.FromMinutes(20), s.Elapsed);
    }

    [Fact] public void Open_mode_counts_up_and_has_no_deadline()
    {
        var s = SessionEngine.Evaluate(Make(0, mode: SessionMode.Open), T0.AddMinutes(90));
        Assert.Equal(SessionPhase.Active, s.Phase);
        Assert.Equal(TimeSpan.FromMinutes(90), s.Elapsed);
        Assert.Null(s.Remaining); Assert.Null(s.GraceEndsAt);
    }

    [Fact] public void Command_signature_roundtrip_and_tamper()
    {
        var secret = CommandSigner.SecretFromKey("abc");
        var c = new CommandMsg(Guid.NewGuid(), "lock", null, T0, T0.AddSeconds(30), "");
        c = c with { Signature = CommandSigner.Sign(secret, c) };
        Assert.True(CommandSigner.Verify(secret, c));
        Assert.False(CommandSigner.Verify(secret, c with { Type = "shutdown" }));
        Assert.False(CommandSigner.Verify(CommandSigner.SecretFromKey("other"), c));
    }
}
