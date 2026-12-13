namespace Gropik.Core;

public enum SessionMode { Countdown, Open }
public enum SessionPhase { Active, Paused, Grace, Expired, Ended }
public enum LedgerKind { Purchased, Free, Extension, Adjustment }

public sealed record LedgerEntry(LedgerKind Kind, int Minutes, DateTimeOffset At, string? Note = null, long AmountMinor = 0);
public sealed record PauseSpan(DateTimeOffset From, DateTimeOffset? To, string? Reason = null);

/// <summary>Everything needed to compute a session at any moment. Time is never stored as a counter.</summary>
public sealed record SessionRecord(
    long Id, long PcId, SessionMode Mode, DateTimeOffset StartedAt, int GraceMinutes,
    DateTimeOffset? EndedAt, string? EndReason,
    IReadOnlyList<LedgerEntry> Ledger, IReadOnlyList<PauseSpan> Pauses,
    string? PlanName = null, long RatePerHourMinor = 0, int MinMinutes = 0);

public sealed record SessionSnapshot(
    long SessionId, SessionPhase Phase, TimeSpan Elapsed, TimeSpan? Remaining,
    DateTimeOffset? ActiveEndsAt, DateTimeOffset? GraceEndsAt);
