using Gropik.Core;
using Microsoft.Data.Sqlite;

namespace Gropik.Server;

public sealed record MaintenanceStartReq(string Reason, int? Minutes);
public sealed record MaintenanceExtendReq(int Minutes);

/// <summary>
/// Maintenance mode: a technician takes a PC out of service (no billing, desktop unlocked) for a limited time.
/// Always tied to a named staff member and a reason, always audited, always ends on its own.
/// </summary>
public sealed class MaintenanceService(MaintenanceStore store, SessionService sessions, SettingsService settings, Audit audit,
    PcRegistry reg, CommandDispatcher commands, Db db, ILogger<MaintenanceService> log)
{
    readonly Dictionary<string, (int fails, DateTimeOffset until)> _fails = new();
    readonly object _l = new();

    public async Task<MaintenanceInfo> StartAsync(long pcId, StaffUser by, string? reason, int? minutes, string via)
    {
        if (!reg.Exists(pcId)) throw new ApiException(404, "PC not found.");
        reason = (reason ?? "").Trim();
        if (reason.Length is < 3 or > 200) throw new ApiException(400, "A reason is required (3 to 200 characters).");
        var mins = minutes ?? settings.GetInt("maintenance_minutes", 30);
        if (mins is < 1 or > 480) throw new ApiException(400, "Maintenance time must be 1 to 480 minutes.");
        store.Start(pcId, by.Id, reason, via, mins, DateTimeOffset.UtcNow);
        audit.Write(by.Id, pcId, "maintenance.start", $"{reason} ({mins} min, via {via})");
        await sessions.PushSyncAsync(pcId);
        return store.LoadOpen(pcId)!;
    }

    public async Task ExtendAsync(long pcId, int minutes, StaffUser by)
    {
        if (minutes is < 1 or > 480) throw new ApiException(400, "Extension must be 1 to 480 minutes.");
        store.Extend(pcId, minutes);
        audit.Write(by.Id, pcId, "maintenance.extend", $"+{minutes} min");
        await sessions.PushSyncAsync(pcId);
    }

    public async Task EndAsync(long pcId, StaffUser by)
    {
        var m = store.End(pcId, "ended_by_staff", DateTimeOffset.UtcNow);
        audit.Write(by.Id, pcId, "maintenance.end", m.Reason);
        await sessions.PushSyncAsync(pcId);
        _ = commands.TrySendAsync(pcId, CommandTypes.Lock, by.Id);
    }

    /// <summary>Staff signs in on the PC's lock screen with username + PIN + reason.</summary>
    public async Task<MaintenanceResult> StartByPinAsync(long pcId, MaintenanceRequest r)
    {
        var user = (r.Username ?? "").Trim().ToLowerInvariant();
        if (user.Length is < 1 or > 40 || (r.Pin ?? "").Length is < 1 or > 32) return new(false, "Wrong username or PIN.", null);

        var keys = new[] { $"pc:{pcId}", $"user:{user}" };
        lock (_l)
            if (keys.Any(k => _fails.TryGetValue(k, out var f) && f.fails >= 5 && f.until > DateTimeOffset.UtcNow))
                return new(false, "Too many wrong attempts. Wait 5 minutes.", null);

        StaffUser? staff = null;
        using (var c = db.Open())
        {
            var row = c.Query("SELECT id,username,display_name,role,pin_hash FROM staff WHERE username=$u AND active=1 AND pin_hash IS NOT NULL",
                x => (u: new StaffUser(x.GetInt64(0), x.GetString(1), x.GetString(2), x.GetString(3)), hash: x.GetString(4)), ("$u", user)).FirstOrDefault();
            if (row.hash is not null && Auth.VerifySecret(r.Pin!, row.hash)) staff = row.u;
        }

        if (staff is null)
        {
            lock (_l) foreach (var k in keys) { _fails.TryGetValue(k, out var f); _fails[k] = (f.fails + 1, DateTimeOffset.UtcNow.AddMinutes(5)); }
            audit.Write(null, pcId, "maintenance.pin_failed", user);
            return new(false, "Wrong username or PIN.", null);
        }
        lock (_l) foreach (var k in keys) _fails.Remove(k);

        try
        {
            var m = await StartAsync(pcId, staff, r.Reason, null, "pin");
            return new(true, null, m.EndsAt);
        }
        catch (ApiException ex) { return new(false, ex.Message, null); }
    }

    /// <summary>Called every second: ends maintenance windows that ran out and locks the PC again.</summary>
    public async Task TickAsync()
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var m in store.OpenAll().Where(x => x.EndsAt <= now))
        {
            try
            {
                store.End(m.PcId, "expired", now);
                audit.Write(null, m.PcId, "maintenance.expired", $"{m.StaffName}: {m.Reason}");
                await sessions.PushSyncAsync(m.PcId);
                _ = commands.TrySendAsync(m.PcId, CommandTypes.Lock, null);
            }
            catch (Exception ex) { log.LogError(ex, "Maintenance tick failed for PC {Id}", m.PcId); }
        }
    }
}
