using Gropik.Core;

namespace Gropik.Server;

public sealed record MaintenanceInfo(long Id, long PcId, long StaffId, string StaffName, string Reason, DateTimeOffset StartedAt, DateTimeOffset EndsAt);

public sealed class MaintenanceStore(Db db)
{
    const string Select = @"SELECT m.id,m.pc_id,m.staff_id,s.display_name,m.reason,m.started_at,m.ends_at
                            FROM maintenance_sessions m JOIN staff s ON s.id=m.staff_id WHERE m.ended_at IS NULL";
    static MaintenanceInfo Map(Microsoft.Data.Sqlite.SqliteDataReader r) =>
        new(r.GetInt64(0), r.GetInt64(1), r.GetInt64(2), r.GetString(3), r.GetString(4), Db.Parse(r.GetString(5)), Db.Parse(r.GetString(6)));

    public MaintenanceInfo? LoadOpen(long pcId) { using var c = db.Open(); return c.Query(Select + " AND m.pc_id=$p", Map, ("$p", pcId)).FirstOrDefault(); }
    public List<MaintenanceInfo> OpenAll() { using var c = db.Open(); return c.Query(Select, Map); }

    public void Start(long pcId, long staffId, string reason, string via, int minutes, DateTimeOffset now) => db.Tx(c =>
    {
        if (c.Scalar<long>("SELECT COUNT(*) FROM maintenance_sessions WHERE pc_id=$p AND ended_at IS NULL", ("$p", pcId)) > 0)
            throw new ApiException(409, "This PC is already in maintenance mode.");
        if (c.Scalar<long>("SELECT COUNT(*) FROM sessions WHERE pc_id=$p AND ended_at IS NULL", ("$p", pcId)) > 0)
            throw new ApiException(409, "This PC has a running session. End it before starting maintenance.");
        c.Exec("INSERT INTO maintenance_sessions(pc_id,staff_id,reason,via,started_at,ends_at) VALUES($p,$s,$r,$v,$t,$e)",
            ("$p", pcId), ("$s", staffId), ("$r", reason), ("$v", via), ("$t", Db.Iso(now)), ("$e", Db.Iso(now.AddMinutes(minutes))));
        return 0;
    });

    public void Extend(long pcId, int minutes) => db.Tx(c =>
    {
        var ends = c.Scalar<string>("SELECT ends_at FROM maintenance_sessions WHERE pc_id=$p AND ended_at IS NULL", ("$p", pcId))
                   ?? throw new ApiException(409, "This PC is not in maintenance mode.");
        c.Exec("UPDATE maintenance_sessions SET ends_at=$e WHERE pc_id=$p AND ended_at IS NULL", ("$e", Db.Iso(Db.Parse(ends).AddMinutes(minutes))), ("$p", pcId));
        return 0;
    });

    public MaintenanceInfo End(long pcId, string reason, DateTimeOffset now)
    {
        var m = LoadOpen(pcId) ?? throw new ApiException(409, "This PC is not in maintenance mode.");
        db.Tx(c => c.Exec("UPDATE maintenance_sessions SET ended_at=$t,end_reason=$r WHERE id=$i AND ended_at IS NULL", ("$t", Db.Iso(now)), ("$r", reason), ("$i", m.Id)));
        return m;
    }
}
