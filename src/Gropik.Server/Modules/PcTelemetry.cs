using System.Collections.Concurrent;
using System.Text.Json;
using Gropik.Core;

namespace Gropik.Server;

/// <summary>Live numbers live in memory only; hardware details are saved so they stay visible while a PC is off.</summary>
public sealed class PcTelemetry(Db db)
{
    readonly ConcurrentDictionary<long, (LiveMsg live, DateTimeOffset at)> _live = new();

    public void SetLive(long pcId, LiveMsg m) => _live[pcId] = (TelemetryRules.Clean(m), DateTimeOffset.UtcNow);

    public (LiveMsg live, DateTimeOffset at)? GetLive(long pcId, TimeSpan maxAge) =>
        _live.TryGetValue(pcId, out var v) && DateTimeOffset.UtcNow - v.at <= maxAge ? v : null;

    public void Forget(long pcId) => _live.TryRemove(pcId, out _);

    public void SetInfo(long pcId, SystemInfoMsg m)
    {
        var json = JsonSerializer.Serialize(TelemetryRules.Clean(m));
        using var c = db.Open();
        c.Exec("INSERT INTO pc_info(pc_id,json,updated_at) VALUES($i,$j,$t) ON CONFLICT(pc_id) DO UPDATE SET json=$j,updated_at=$t",
            ("$i", pcId), ("$j", json), ("$t", Db.Iso(DateTimeOffset.UtcNow)));
    }

    public (SystemInfoMsg info, DateTimeOffset at)? GetInfo(long pcId)
    {
        using var c = db.Open();
        var row = c.Query("SELECT json,updated_at FROM pc_info WHERE pc_id=$i", r => (r.GetString(0), r.GetString(1)), ("$i", pcId)).FirstOrDefault();
        if (row.Item1 is null) return null;
        var info = JsonSerializer.Deserialize<SystemInfoMsg>(row.Item1);
        return info is null ? null : (info, Db.Parse(row.Item2));
    }
}
