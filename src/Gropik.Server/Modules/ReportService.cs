using System.Globalization;
using System.Text;
using Gropik.Core;

namespace Gropik.Server;

/// <summary>
/// Loads sessions for a range of café days (in this PC's local time zone) and the same-length period before it, and hands them to
/// the pure ReportBuilder. Read-only: nothing here changes any data.
/// </summary>
public sealed class ReportService(Db db, SessionStore store)
{
    static readonly TimeZoneInfo Tz = TimeZoneInfo.Local;

    static DateTimeOffset StartOfDay(DateOnly d)
    {
        var local = d.ToDateTime(TimeOnly.MinValue);
        return new DateTimeOffset(local, Tz.GetUtcOffset(local));
    }

    public static (DateOnly from, DateOnly to) ParseRange(string? from, string? to)
    {
        if (!DateOnly.TryParseExact(from, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var f)
            || !DateOnly.TryParseExact(to, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t))
            throw new ApiException(400, "Dates must look like 2026-12-31.");
        if (t < f) throw new ApiException(400, "The end date is before the start date.");
        if (t.DayNumber - f.DayNumber + 1 > 366) throw new ApiException(400, "A report can cover at most 366 days.");
        return (f, t);
    }

    List<ReportSession> Load(DateTimeOffset fromUtc, DateTimeOffset toUtc, DateTimeOffset now)
    {
        using var c = db.Open();
        var rows = c.Query(@"SELECT s.id,p.name,COALESCE(st.display_name,'system'),s.final_amount_minor
                             FROM sessions s JOIN pcs p ON p.id=s.pc_id LEFT JOIN staff st ON st.id=s.started_by
                             WHERE s.started_at >= $f AND s.started_at < $t ORDER BY s.started_at",
            r => (id: r.GetInt64(0), pc: r.GetString(1), staff: r.GetString(2), final: r.IsDBNull(3) ? (long?)null : r.GetInt64(3)),
            ("$f", Db.Iso(fromUtc)), ("$t", Db.Iso(toUtc)));
        var list = new List<ReportSession>(rows.Count);
        foreach (var r in rows)
        {
            var rec = store.Load(r.id);
            var amount = r.final ?? (rec.EndedAt is null ? SessionPricing.Amount(rec, SessionEngine.Evaluate(rec, now)) : rec.Ledger.Sum(l => l.AmountMinor));
            list.Add(new ReportSession(rec, r.pc, r.staff, amount));
        }
        return list;
    }

    public ReportResult Build(DateOnly from, DateOnly to)
    {
        var now = DateTimeOffset.UtcNow;
        var days = to.DayNumber - from.DayNumber + 1;
        var fromUtc = StartOfDay(from); var toUtc = StartOfDay(to.AddDays(1));
        var current = Load(fromUtc, toUtc, now);
        var previous = Load(StartOfDay(from.AddDays(-days)), fromUtc, now);
        using var c = db.Open();
        var resets = c.Query("SELECT COALESCE(st.display_name,'system') FROM audit_log a LEFT JOIN staff st ON st.id=a.staff_id WHERE a.action='session.reset' AND a.at >= $f AND a.at < $t",
            r => r.GetString(0), ("$f", Db.Iso(fromUtc)), ("$t", Db.Iso(toUtc)));
        var pcs = c.Query("SELECT name FROM pcs ORDER BY name", r => r.GetString(0));
        return ReportBuilder.Build(current, previous, resets, pcs, from, to, Tz, now);
    }

    /// <summary>One row per session, for an accountant or a spreadsheet. Cells that could be read as formulas are neutralised.</summary>
    public string Csv(DateOnly from, DateOnly to)
    {
        var now = DateTimeOffset.UtcNow;
        var rows = Load(StartOfDay(from), StartOfDay(to.AddDays(1)), now);
        string Cell(string? v)
        {
            v ??= "";
            if (v.Length > 0 && "=+-@\t\r".Contains(v[0])) v = "'" + v;
            return v.Contains(',') || v.Contains('"') || v.Contains('\n') ? "\"" + v.Replace("\"", "\"\"") + "\"" : v;
        }
        string Money(long m) => (m / 100m).ToString("0.00", CultureInfo.InvariantCulture);
        string Time(DateTimeOffset? t) => t is null ? "" : TimeZoneInfo.ConvertTime(t.Value, Tz).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

        var sb = new StringBuilder();
        sb.AppendLine("Session,PC,Started by,Plan,Mode,Started,Ended,Play minutes,Amount,Status");
        foreach (var s in rows)
        {
            var r = s.Rec;
            var play = SessionEngine.Evaluate(r, r.EndedAt ?? now).Elapsed.TotalMinutes;
            sb.AppendLine(string.Join(",", r.Id, Cell(s.PcName), Cell(s.StaffName), Cell(r.PlanName ?? "Custom"), r.Mode, Time(r.StartedAt), Time(r.EndedAt),
                play.ToString("0.0", CultureInfo.InvariantCulture), Money(s.AmountMinor), r.EndedAt is null ? "running" : (r.EndReason ?? "ended")));
        }
        return sb.ToString();
    }
}
