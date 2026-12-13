using Gropik.Core;
using Microsoft.Data.Sqlite;

namespace Gropik.Server;

/// <summary>Everything decided when a session starts. Plan details are copied in, so later plan edits never change a running session.</summary>
public sealed record StartSpec(SessionMode Mode, int PaidMinutes, int FreeMinutes, int GraceMinutes, long PriceMinor,
    long? PlanId, string? PlanName, long RatePerHourMinor, int MinMinutes);

public sealed record EndedSession(long Id, long AmountMinor);

/// <summary>All session persistence. Mutations are transactional and validated here.</summary>
public sealed class SessionStore(Db db)
{
    public SessionRecord? LoadOpen(long pcId)
    {
        using var c = db.Open();
        var id = c.Scalar<long?>("SELECT id FROM sessions WHERE pc_id=$p AND ended_at IS NULL", ("$p", pcId));
        return id is null ? null : Load(c, id.Value);
    }

    public List<long> OpenSessionIds()
    {
        using var c = db.Open();
        return c.Query("SELECT id FROM sessions WHERE ended_at IS NULL", r => r.GetInt64(0));
    }

    public SessionRecord Load(long id) { using var c = db.Open(); return Load(c, id); }

    static SessionRecord Load(SqliteConnection c, long id)
    {
        var s = c.Query("SELECT id,pc_id,mode,started_at,grace_minutes,ended_at,end_reason,plan_name,rate_per_hour_minor,min_minutes FROM sessions WHERE id=$i",
            r => (id: r.GetInt64(0), pc: r.GetInt64(1), mode: Enum.Parse<SessionMode>(r.GetString(2)), st: Db.Parse(r.GetString(3)), g: r.GetInt32(4),
                  en: r.IsDBNull(5) ? (DateTimeOffset?)null : Db.Parse(r.GetString(5)), why: r.IsDBNull(6) ? null : r.GetString(6),
                  plan: r.IsDBNull(7) ? null : r.GetString(7), rate: r.GetInt64(8), min: r.GetInt32(9)),
            ("$i", id)).FirstOrDefault();
        if (s.id == 0) throw new ApiException(404, "Session not found");
        var ledger = c.Query("SELECT kind,minutes,at,note,amount_minor FROM session_ledger WHERE session_id=$i ORDER BY id",
            r => new LedgerEntry(Enum.Parse<LedgerKind>(r.GetString(0)), r.GetInt32(1), Db.Parse(r.GetString(2)), r.IsDBNull(3) ? null : r.GetString(3), r.GetInt64(4)), ("$i", id));
        var pauses = c.Query("SELECT from_at,to_at,reason FROM session_pauses WHERE session_id=$i ORDER BY id",
            r => new PauseSpan(Db.Parse(r.GetString(0)), r.IsDBNull(1) ? null : Db.Parse(r.GetString(1)), r.IsDBNull(2) ? null : r.GetString(2)), ("$i", id));
        return new SessionRecord(s.id, s.pc, s.mode, s.st, s.g, s.en, s.why, ledger, pauses, s.plan, s.rate, s.min);
    }

    public long Start(long pcId, StartSpec sp, long staffId, DateTimeOffset now)
    {
        if (sp.Mode == SessionMode.Countdown && sp.PaidMinutes + sp.FreeMinutes <= 0) throw new ApiException(400, "Countdown sessions need at least 1 minute.");
        if (sp.PaidMinutes < 0 || sp.FreeMinutes < 0 || sp.GraceMinutes < 0) throw new ApiException(400, "Minutes cannot be negative.");
        return db.Tx(c =>
        {
            if (c.Scalar<long>("SELECT COUNT(*) FROM sessions WHERE pc_id=$p AND ended_at IS NULL", ("$p", pcId)) > 0)
                throw new ApiException(409, "This PC already has an open session.");
            c.Exec(@"INSERT INTO sessions(pc_id,mode,started_at,grace_minutes,started_by,plan_id,plan_name,rate_per_hour_minor,min_minutes)
                     VALUES($p,$m,$t,$g,$s,$pi,$pn,$r,$mm)",
                ("$p", pcId), ("$m", sp.Mode.ToString()), ("$t", Db.Iso(now)), ("$g", sp.GraceMinutes), ("$s", staffId),
                ("$pi", sp.PlanId), ("$pn", sp.PlanName), ("$r", sp.RatePerHourMinor), ("$mm", sp.MinMinutes));
            var id = c.Scalar<long>("SELECT last_insert_rowid()");
            if (sp.Mode == SessionMode.Countdown)
            {
                if (sp.PaidMinutes > 0) Ledger(c, id, LedgerKind.Purchased, sp.PaidMinutes, now, sp.PlanName, staffId, sp.PriceMinor);
                if (sp.FreeMinutes > 0) Ledger(c, id, LedgerKind.Free, sp.FreeMinutes, now, "free time", staffId, 0);
            }
            else if (sp.PriceMinor > 0) Ledger(c, id, LedgerKind.Adjustment, 0, now, sp.PlanName ?? "start charge", staffId, sp.PriceMinor);
            return id;
        });
    }

    static void Ledger(SqliteConnection c, long id, LedgerKind k, int min, DateTimeOffset at, string? note, long staffId, long amountMinor) =>
        c.Exec("INSERT INTO session_ledger(session_id,kind,minutes,at,note,staff_id,amount_minor) VALUES($i,$k,$m,$a,$n,$s,$amt)",
            ("$i", id), ("$k", k.ToString()), ("$m", min), ("$a", Db.Iso(at)), ("$n", note), ("$s", staffId), ("$amt", amountMinor));

    SessionRecord OpenOrThrow(SqliteConnection c, long pcId)
    {
        var id = c.Scalar<long?>("SELECT id FROM sessions WHERE pc_id=$p AND ended_at IS NULL", ("$p", pcId));
        if (id is null) throw new ApiException(409, "This PC has no open session.");
        return Load(c, id.Value);
    }

    public void Pause(long pcId, DateTimeOffset now) => db.Tx(c =>
    {
        var s = OpenOrThrow(c, pcId);
        if (s.Pauses.Any(p => p.To is null)) throw new ApiException(409, "Session is already paused.");
        c.Exec("INSERT INTO session_pauses(session_id,from_at) VALUES($i,$t)", ("$i", s.Id), ("$t", Db.Iso(now)));
        return 0;
    });

    /// <summary>Records time the PC was down. A closed span resumes the session by itself; an open span waits for staff.</summary>
    public void AddInterruption(long pcId, DateTimeOffset from, DateTimeOffset? to, string reason) => db.Tx(c =>
    {
        var s = OpenOrThrow(c, pcId);
        if (from < s.StartedAt) from = s.StartedAt;
        c.Exec("INSERT INTO session_pauses(session_id,from_at,to_at,reason) VALUES($i,$f,$t,$r)",
            ("$i", s.Id), ("$f", Db.Iso(from)), ("$t", to is null ? null : Db.Iso(to.Value)), ("$r", reason));
        return 0;
    });

    public void Resume(long pcId, DateTimeOffset now) => db.Tx(c =>
    {
        var s = OpenOrThrow(c, pcId);
        if (!s.Pauses.Any(p => p.To is null)) throw new ApiException(409, "Session is not paused.");
        c.Exec("UPDATE session_pauses SET to_at=$t WHERE session_id=$i AND to_at IS NULL", ("$i", s.Id), ("$t", Db.Iso(now)));
        return 0;
    });

    public void Extend(long pcId, int minutes, long priceMinor, string? planName, long staffId, DateTimeOffset now) => db.Tx(c =>
    {
        if (minutes <= 0) throw new ApiException(400, "Extension must be at least 1 minute.");
        var s = OpenOrThrow(c, pcId);
        if (s.Mode == SessionMode.Open) throw new ApiException(409, "Open sessions have no time limit to extend.");
        if (SessionEngine.Evaluate(s, now).Phase == SessionPhase.Expired) throw new ApiException(409, "Session already expired.");
        Ledger(c, s.Id, LedgerKind.Extension, minutes, now, planName, staffId, priceMinor);
        return 0;
    });

    /// <summary>
    /// Puts the timer back to the beginning of the time already sold, with no extra charge. Done as a pause that covers
    /// [start, now]: elapsed time becomes zero and counts again from this moment. Nothing is deleted, so the audit trail is intact.
    /// </summary>
    public SessionSnapshot Reset(long pcId, DateTimeOffset now) => db.Tx(c =>
    {
        var s = OpenOrThrow(c, pcId);
        var before = SessionEngine.Evaluate(s, now);
        if (before.Phase == SessionPhase.Expired) throw new ApiException(409, "Session already expired.");
        c.Exec("INSERT INTO session_pauses(session_id,from_at,to_at,reason) VALUES($i,$f,$t,'reset')", ("$i", s.Id), ("$f", Db.Iso(s.StartedAt)), ("$t", Db.Iso(now)));
        return before;
    });

    public EndedSession End(long pcId, string reason, DateTimeOffset now) => db.Tx(c =>
    {
        var s = OpenOrThrow(c, pcId);
        var amount = SessionPricing.Amount(s, SessionEngine.Evaluate(s, now));
        c.Exec("UPDATE session_pauses SET to_at=$t WHERE session_id=$i AND to_at IS NULL", ("$i", s.Id), ("$t", Db.Iso(now)));
        c.Exec("UPDATE sessions SET ended_at=$t,end_reason=$r,final_amount_minor=$a WHERE id=$i", ("$i", s.Id), ("$t", Db.Iso(now)), ("$r", reason), ("$a", amount));
        return new EndedSession(s.Id, amount);
    });
}
