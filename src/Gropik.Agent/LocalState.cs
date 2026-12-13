using System.Diagnostics;
using System.Text.Json;
using Gropik.Core;

namespace Gropik.Agent;

/// <summary>
/// Last session sync from the server plus a monotonic stopwatch, so the agent can keep counting down
/// (and lock at the end of grace) while the server is unreachable or after the agent restarts.
/// </summary>
public sealed class LocalState
{
    record Saved(SessionSync Sync, DateTimeOffset ServerNow);
    static string File_ => Path.Combine(AgentConfig.Dir, "state.json");
    readonly object _l = new();
    SessionSync? _sync; DateTimeOffset _serverAtSync; long _tickAtSync;

    public void Apply(SessionSync s)
    {
        lock (_l) { _sync = s; _serverAtSync = s.ServerTime; _tickAtSync = Stopwatch.GetTimestamp(); }
        try
        {
            Directory.CreateDirectory(AgentConfig.Dir);
            System.IO.File.WriteAllText(File_, JsonSerializer.Serialize(new Saved(s, s.ServerTime)));
        }
        catch { /* best effort */ }
    }

    public void LoadFromDisk()
    {
        try
        {
            if (!System.IO.File.Exists(File_)) return;
            var saved = JsonSerializer.Deserialize<Saved>(System.IO.File.ReadAllText(File_));
            if (saved?.Sync is null) return;
            // Resume where it stopped: the time the PC was off is NOT counted. The server confirms (and corrects) this on reconnect.
            lock (_l) { _sync = saved.Sync; _serverAtSync = saved.ServerNow; _tickAtSync = Stopwatch.GetTimestamp(); }
        }
        catch { /* ignore corrupt state */ }
    }

    /// <summary>Saves "what time it is on the server's clock" every few seconds, so a power cut loses at most that much.</summary>
    public void PersistTick()
    {
        SessionSync? s; DateTimeOffset now;
        lock (_l) { s = _sync; now = _sync is null ? default : _serverAtSync + Stopwatch.GetElapsedTime(_tickAtSync); }
        if (s is null) return;
        try { Directory.CreateDirectory(AgentConfig.Dir); System.IO.File.WriteAllText(File_, JsonSerializer.Serialize(new Saved(s, now))); } catch { /* best effort */ }
    }

    public SessionSync? Peek() { lock (_l) return _sync; }
    public bool HasSession() { lock (_l) return _sync?.SessionId is not null; }
    public bool HasMaintenance() { lock (_l) return _sync?.MaintenanceEndsAt is not null; }

    /// <summary>True when a maintenance window has passed its end time (used while the server is unreachable).</summary>
    public bool MaintenanceExpired()
    {
        lock (_l)
        {
            if (_sync?.MaintenanceEndsAt is not { } m) return false;
            return _serverAtSync + Stopwatch.GetElapsedTime(_tickAtSync) >= m;
        }
    }

    public DateTimeOffset ServerNow()
    {
        lock (_l) return _sync is null ? DateTimeOffset.UtcNow : _serverAtSync + Stopwatch.GetElapsedTime(_tickAtSync);
    }

    /// <summary>True when an active countdown has passed the end of its grace time.</summary>
    public bool GraceExpired()
    {
        lock (_l)
        {
            if (_sync?.GraceEndsAt is not { } g) return false;
            return _serverAtSync + Stopwatch.GetElapsedTime(_tickAtSync) >= g;
        }
    }
}
