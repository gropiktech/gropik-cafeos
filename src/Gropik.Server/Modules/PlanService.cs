using Gropik.Core;

namespace Gropik.Server;

public sealed record PlanReq(string Name, string Kind, int? Minutes, long PriceMinor, long RatePerHourMinor, int MinMinutes,
    int? FreeMinutes, int? GraceMinutes, bool Active, int SortOrder);

public sealed record PlanRow(long Id, string Name, string Kind, int? Minutes, long PriceMinor, long RatePerHourMinor, int MinMinutes,
    int? FreeMinutes, int? GraceMinutes, bool Active, int SortOrder);

/// <summary>
/// Plans are the price list: "1 Hour = 10.00", an open timer, anything you create. Nothing about prices or durations lives in the code.
/// A session can also use no plan at all ("custom"): staff type the minutes and price.
/// </summary>
public sealed class PlanService(Db db, Audit audit, SettingsService settings)
{
    const long MaxMoney = 10_000_000;     // 100,000.00 in minor units: a typo guard, not a business rule
    const string Cols = "id,name,kind,minutes,price_minor,rate_per_hour_minor,min_minutes,free_minutes,grace_minutes,active,sort_order";

    static PlanRow Map(Microsoft.Data.Sqlite.SqliteDataReader r) =>
        new(r.GetInt64(0), r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetInt32(3), r.GetInt64(4), r.GetInt64(5), r.GetInt32(6),
            r.IsDBNull(7) ? null : r.GetInt32(7), r.IsDBNull(8) ? null : r.GetInt32(8), r.GetInt32(9) == 1, r.GetInt32(10));

    public List<PlanRow> List(bool includeInactive)
    {
        using var c = db.Open();
        return c.Query($"SELECT {Cols} FROM plans WHERE ($all=1 OR active=1) ORDER BY sort_order, name", Map, ("$all", includeInactive ? 1 : 0));
    }

    public PlanRow? Get(long id) { using var c = db.Open(); return c.Query($"SELECT {Cols} FROM plans WHERE id=$i", Map, ("$i", id)).FirstOrDefault(); }

    static void Validate(PlanReq r)
    {
        var name = (r.Name ?? "").Trim();
        if (name.Length is < 1 or > 40) throw new ApiException(400, "The plan name must be 1 to 40 characters.");
        if (r.Kind is not ("timed" or "open")) throw new ApiException(400, "The plan type must be timed or open.");
        if (r.Kind == "timed" && r.Minutes is null or < 1 or > 10080) throw new ApiException(400, "A timed plan needs 1 to 10080 minutes.");
        if (r.PriceMinor is < 0 or > MaxMoney || r.RatePerHourMinor is < 0 or > MaxMoney) throw new ApiException(400, "The price is out of range.");
        if (r.MinMinutes is < 0 or > 1440) throw new ApiException(400, "The minimum minutes must be 0 to 1440.");
        if (r.FreeMinutes is < 0 or > 1440 || r.GraceMinutes is < 0 or > 1440) throw new ApiException(400, "Free and grace minutes must be 0 to 1440.");
        if (r.SortOrder is < -1000 or > 1000) throw new ApiException(400, "The sort order must be between -1000 and 1000.");
    }

    public long Create(StaffUser by, PlanReq r)
    {
        Validate(r);
        var name = r.Name.Trim();
        var id = db.Tx(c =>
        {
            if (c.Scalar<long>("SELECT COUNT(*) FROM plans WHERE lower(name)=lower($n)", ("$n", name)) > 0) throw new ApiException(409, "A plan with this name already exists.");
            c.Exec(@"INSERT INTO plans(name,kind,minutes,price_minor,rate_per_hour_minor,min_minutes,free_minutes,grace_minutes,active,sort_order,created_at)
                     VALUES($n,$k,$m,$p,$r,$mm,$f,$g,$a,$s,$t)",
                ("$n", name), ("$k", r.Kind), ("$m", r.Kind == "timed" ? r.Minutes : null), ("$p", r.Kind == "open" ? 0 : r.PriceMinor), ("$r", r.Kind == "open" ? r.RatePerHourMinor : 0), ("$mm", r.Kind == "open" ? r.MinMinutes : 0),
                ("$f", r.FreeMinutes), ("$g", r.GraceMinutes), ("$a", r.Active ? 1 : 0), ("$s", r.SortOrder), ("$t", Db.Iso(DateTimeOffset.UtcNow)));
            return c.Scalar<long>("SELECT last_insert_rowid()");
        });
        audit.Write(by.Id, null, "plan.created", Describe(name, r));
        return id;
    }

    public void Update(StaffUser by, long id, PlanReq r)
    {
        Validate(r);
        var name = r.Name.Trim();
        db.Tx(c =>
        {
            if (c.Scalar<long>("SELECT COUNT(*) FROM plans WHERE lower(name)=lower($n) AND id<>$i", ("$n", name), ("$i", id)) > 0) throw new ApiException(409, "A plan with this name already exists.");
            var n = c.Exec(@"UPDATE plans SET name=$n,kind=$k,minutes=$m,price_minor=$p,rate_per_hour_minor=$r,min_minutes=$mm,free_minutes=$f,grace_minutes=$g,active=$a,sort_order=$s WHERE id=$i",
                ("$n", name), ("$k", r.Kind), ("$m", r.Kind == "timed" ? r.Minutes : null), ("$p", r.Kind == "open" ? 0 : r.PriceMinor), ("$r", r.Kind == "open" ? r.RatePerHourMinor : 0), ("$mm", r.Kind == "open" ? r.MinMinutes : 0),
                ("$f", r.FreeMinutes), ("$g", r.GraceMinutes), ("$a", r.Active ? 1 : 0), ("$s", r.SortOrder), ("$i", id));
            if (n == 0) throw new ApiException(404, "Plan not found.");
            return 0;
        });
        audit.Write(by.Id, null, "plan.updated", Describe(name, r));
    }

    static string Describe(string name, PlanReq r) =>
        $"{name}: {(r.Kind == "timed" ? $"{r.Minutes} min for {r.PriceMinor}" : $"open, {r.RatePerHourMinor}/hour, min {r.MinMinutes} min")}{(r.Active ? "" : " (disabled)")}";

    /// <summary>Turns a start request into concrete numbers: from a plan, or a custom timer, with the settings as defaults.</summary>
    public StartSpec ResolveStart(StartReq r)
    {
        var free = r.FreeMinutes; var grace = r.GraceMinutes;
        if (r.PriceMinor is < 0 or > MaxMoney) throw new ApiException(400, "The price is out of range.");
        if (r.PlanId is { } pid)
        {
            var p = Get(pid);
            if (p is null || !p.Active) throw new ApiException(400, "That plan does not exist or is turned off.");
            return new StartSpec(p.Kind == "open" ? SessionMode.Open : SessionMode.Countdown, p.Kind == "open" ? 0 : p.Minutes ?? 0,
                free ?? p.FreeMinutes ?? settings.GetInt("free_minutes", 5), grace ?? p.GraceMinutes ?? settings.GetInt("grace_minutes", 2),
                r.PriceMinor ?? p.PriceMinor, p.Id, p.Name, p.RatePerHourMinor, p.MinMinutes);
        }
        var mode = r.Mode ?? SessionMode.Countdown;
        return new StartSpec(mode, mode == SessionMode.Open ? 0 : r.Minutes, free ?? settings.GetInt("free_minutes", 5), grace ?? settings.GetInt("grace_minutes", 2),
            r.PriceMinor ?? 0, null, null, 0, 0);
    }

    /// <summary>Adding time: from a timed plan (its minutes and price) or custom minutes and an optional price.</summary>
    public (int minutes, long price, string? name) ResolveExtend(ExtendReq r)
    {
        if (r.PriceMinor is < 0 or > MaxMoney) throw new ApiException(400, "The price is out of range.");
        if (r.PlanId is { } pid)
        {
            var p = Get(pid);
            if (p is null || !p.Active) throw new ApiException(400, "That plan does not exist or is turned off.");
            if (p.Kind != "timed" || p.Minutes is null) throw new ApiException(400, "Only timed plans can be used to add time.");
            return (p.Minutes.Value, r.PriceMinor ?? p.PriceMinor, p.Name);
        }
        if (r.Minutes <= 0) throw new ApiException(400, "Extension must be at least 1 minute.");
        return (r.Minutes, r.PriceMinor ?? 0, null);
    }
}
