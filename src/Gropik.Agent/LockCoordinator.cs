using Gropik.Core;

namespace Gropik.Agent;

public enum LockMode { Locked, UnlockedSession, UnlockedAdmin, UnlockedMaintenance }

/// <summary>
/// Decides whether the PC is locked. The Launcher only draws it.
///   Session running (active or grace) -> unlocked.   Session paused -> locked.
///   Session ended or expired          -> locked.     Staff "Unlock" with no session -> stays unlocked until the next Lock.
///   Maintenance window open (staff PIN or dashboard) -> unlocked until it ends; the server ends it and the PC locks again.
/// The mode is saved to disk, so a restart does not hand out a free unlocked PC.
/// </summary>
public sealed class LockCoordinator(UiBridge bridge, ILogger<LockCoordinator> log)
{
    static string FilePath => Path.Combine(AgentConfig.Dir, "lock.json");
    readonly object _l = new();
    LockMode _mode = Load();

    bool _offlineFree; DateTime _holdUntil = DateTime.MinValue;

    /// <summary>Locked as far as the customer can see. Free use (server unreachable for too long) and the short warning after the server returns both keep the PC open.</summary>
    public bool IsLocked { get { lock (_l) return _mode == LockMode.Locked && !_offlineFree && DateTime.UtcNow >= _holdUntil; } }
    public bool OfflineFree { get { lock (_l) return _offlineFree; } }

    /// <summary>
    /// Free use: the server has been unreachable for the time the server's own settings allow. When the server returns, normal control
    /// resumes after a warning of returnSeconds (a session started meanwhile simply keeps the PC open).
    /// </summary>
    public void SetOfflineFreeUse(bool free, int returnSeconds)
    {
        string? note = null;
        lock (_l)
        {
            if (free == _offlineFree) return;
            _offlineFree = free;
            if (free) { _holdUntil = DateTime.MinValue; log.LogWarning("The server has been unreachable too long: this PC is in free use until it returns."); }
            else if (_mode == LockMode.Locked && returnSeconds > 0)
            {
                var n = Math.Clamp(returnSeconds, 5, 600);
                _holdUntil = DateTime.UtcNow.AddSeconds(n);
                note = $"The server is back. This PC will lock in {n} seconds unless staff start a session for it.";
            }
        }
        if (note is not null) bridge.SendMessage(note);
    }

    static LockMode Load()
    {
        try { if (File.Exists(FilePath) && Enum.TryParse<LockMode>(File.ReadAllText(FilePath).Trim(), out var m)) return m; } catch { }
        return LockMode.Locked;
    }

    void Set(LockMode m)
    {
        lock (_l)
        {
            if (_mode == m) return;
            _mode = m;
            try { Directory.CreateDirectory(AgentConfig.Dir); File.WriteAllText(FilePath, m.ToString()); } catch { }
        }
        log.LogInformation("Lock mode: {Mode}", m);
    }

    (bool ok, string? error) Result() =>
        bridge.ClientCount > 0 ? (true, null) : (false, "Saved, but the lock screen app is not running on this PC yet.");

    public Task<(bool ok, string? error)> LockAsync() { Set(LockMode.Locked); return Task.FromResult(Result()); }

    public Task<(bool ok, string? error)> UnlockAsync()
    {
        lock (_l) if (_mode == LockMode.Locked) Set(LockMode.UnlockedAdmin);
        return Task.FromResult(Result());
    }

    public void OnSync(SessionSync s)
    {
        lock (_l)
        {
            if (s.MaintenanceEndsAt is { } m && m > s.ServerTime) { Set(LockMode.UnlockedMaintenance); return; }
            if (_mode == LockMode.UnlockedMaintenance) Set(LockMode.Locked);
            if (s.SessionId is not null) Set(s.Phase == SessionPhase.Paused ? LockMode.Locked : LockMode.UnlockedSession);
            else if (_mode == LockMode.UnlockedSession) Set(LockMode.Locked);
        }
    }

    /// <summary>After a restart: if we were unlocked for a session that has since run out, lock.</summary>
    public void Reconcile(LocalState state)
    {
        lock (_l)
        {
            if (_mode == LockMode.UnlockedSession && (!state.HasSession() || state.GraceExpired())) Set(LockMode.Locked);
            if (_mode == LockMode.UnlockedMaintenance && (!state.HasMaintenance() || state.MaintenanceExpired())) Set(LockMode.Locked);
        }
    }
}
