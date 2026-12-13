using Gropik.Core;
using Microsoft.AspNetCore.SignalR;

namespace Gropik.Server;

/// <summary>Either a plan (PlanId) or a custom timer (Minutes/Mode). PriceMinor overrides the plan price (discounts) or sets a custom price.</summary>
public sealed record StartReq(int Minutes, SessionMode? Mode, int? FreeMinutes, int? GraceMinutes, long? PlanId = null, long? PriceMinor = null);
public sealed record ExtendReq(int Minutes, long? PlanId = null, long? PriceMinor = null);

public sealed class SessionService(SessionStore store, MaintenanceStore maint, PlanService plans, SettingsService settings, Audit audit, PcRegistry reg,
    CommandDispatcher commands, IHubContext<AgentHub> hub, ILogger<SessionService> log)
{
    readonly object _gate = new();

    public SessionSync BuildSync(long pcId)
    {
        var now = DateTimeOffset.UtcNow;
        var rec = store.LoadOpen(pcId);
        var mnt = maint.LoadOpen(pcId)?.EndsAt;
        SessionSync sync;
        if (rec is null) sync = new SessionSync(null, null, null, null, null, now, MaintenanceEndsAt: mnt);
        else
        {
            var s = SessionEngine.Evaluate(rec, now);
            sync = new SessionSync(rec.Id, s.Phase, rec.Mode, s.ActiveEndsAt, s.GraceEndsAt, now,
                (long)s.Elapsed.TotalSeconds, s.Remaining is null ? null : (long)s.Remaining.Value.TotalSeconds, settings.GetInt("warn_minutes", 5), mnt);
        }
        // What a PC should do if it cannot reach this server. It keeps the last copy it received, so the rule still works while we are unreachable.
        return sync with
        {
            OfflineFreeUse = settings.GetInt("offline_free_use", 0) != 0,
            OfflineAfterMinutes = Math.Clamp(settings.GetInt("offline_free_use_minutes", 5), 1, 1440),
            OfflineReturnSeconds = Math.Clamp(settings.GetInt("offline_return_seconds", 60), 0, 600),
            OfflineNeedsNetwork = settings.GetInt("offline_needs_network", 1) != 0,
        };
    }

    /// <summary>After a change in Settings, every connected PC gets the new rules straight away.</summary>
    public async Task PushAllAsync()
    {
        foreach (var id in reg.OnlinePcIds())
            try { await PushSyncAsync(id); } catch (Exception ex) { log.LogDebug(ex, "Could not push settings to PC {Id}", id); }
    }

    /// <summary>A PC reports how long it was in free use while it could not reach us. Visible in the audit log.</summary>
    public void RecordFreeUse(long pcId, int seconds)
    {
        seconds = Math.Clamp(seconds, 0, 7 * 86400);
        if (seconds > 0) audit.Write(null, pcId, "pc.free_use", $"{(seconds + 30) / 60} min of free use while the server could not be reached");
    }

    public async Task PushSyncAsync(long pcId)
    {
        var conn = reg.ConnectionOf(pcId);
        if (conn is not null) await hub.Clients.Client(conn).SendAsync("Sync", BuildSync(pcId));
    }

    void Need(long pcId) { if (!reg.Exists(pcId)) throw new ApiException(404, "PC not found."); }

    public async Task<long> StartAsync(long pcId, StartReq r, StaffUser by)
    {
        Need(pcId);
        if (maint.LoadOpen(pcId) is not null) throw new ApiException(409, "This PC is in maintenance mode. End maintenance first.");
        var spec = plans.ResolveStart(r);
        long id;
        lock (_gate) id = store.Start(pcId, spec, by.Id, DateTimeOffset.UtcNow);
        audit.Write(by.Id, pcId, "session.start",
            $"{spec.PlanName ?? "Custom"}: {spec.Mode}, {spec.PaidMinutes} min + {spec.FreeMinutes} free, {spec.GraceMinutes} grace, price {spec.PriceMinor}");
        await PushSyncAsync(pcId);
        _ = commands.TrySendAsync(pcId, CommandTypes.Unlock, by.Id);
        return id;
    }

    public async Task PauseAsync(long pcId, StaffUser by) { Need(pcId); lock (_gate) store.Pause(pcId, DateTimeOffset.UtcNow); audit.Write(by.Id, pcId, "session.pause"); await PushSyncAsync(pcId); }
    public async Task ResumeAsync(long pcId, StaffUser by) { Need(pcId); lock (_gate) store.Resume(pcId, DateTimeOffset.UtcNow); audit.Write(by.Id, pcId, "session.resume"); await PushSyncAsync(pcId); }

    public async Task ExtendAsync(long pcId, ExtendReq r, StaffUser by)
    {
        Need(pcId);
        var (minutes, price, name) = plans.ResolveExtend(r);
        lock (_gate) store.Extend(pcId, minutes, price, name, by.Id, DateTimeOffset.UtcNow);
        audit.Write(by.Id, pcId, "session.extend", $"+{minutes} min{(name is null ? "" : $" ({name})")}, price {price}");
        await PushSyncAsync(pcId);
    }

    /// <summary>Timer back to the beginning of the time already sold. No new charge. Audited with what it was before.</summary>
    public async Task ResetAsync(long pcId, StaffUser by)
    {
        Need(pcId);
        SessionSnapshot before;
        lock (_gate) before = store.Reset(pcId, DateTimeOffset.UtcNow);
        audit.Write(by.Id, pcId, "session.reset",
            $"was {(int)before.Elapsed.TotalMinutes} min elapsed, {(before.Remaining is { } r ? $"{(int)r.TotalMinutes} min left" : "open timer")}");
        await PushSyncAsync(pcId);
    }

    public async Task EndAsync(long pcId, StaffUser by)
    {
        Need(pcId);
        EndedSession ended; lock (_gate) ended = store.End(pcId, "ended_by_staff", DateTimeOffset.UtcNow);
        audit.Write(by.Id, pcId, "session.end", $"session {ended.Id}, amount {ended.AmountMinor}");
        await PushSyncAsync(pcId);
        _ = commands.TrySendAsync(pcId, CommandTypes.Lock, by.Id);
    }

    /// <summary>
    /// The agent says hello after every connect. If it restarted (power loss, reset, crash) or slept, the time it was down is
    /// given back as a pause: resumed automatically for short outages, or left paused for staff after a long one.
    /// </summary>
    public async Task HelloAsync(long pcId, HelloMsg h)
    {
        var now = DateTimeOffset.UtcNow;
        var runId = ((h.RunId ?? "").Length is > 0 and <= 64) ? h.RunId : null;
        var (lastHb, oldRun) = reg.HeartbeatState(pcId);
        var gap = OutageCredit.Gap(lastHb, now, runId is not null && oldRun is not null && oldRun != runId, Math.Clamp(h.SleptSeconds, 0, 86400));
        reg.RecordAlive(pcId, runId);

        if (gap > TimeSpan.Zero)
        {
            lock (_gate)
            {
                var rec = store.LoadOpen(pcId);
                if (rec is not null && SessionEngine.Evaluate(rec, now).Phase is not (SessionPhase.Paused or SessionPhase.Ended))   // already paused: the clock is stopped anyway
                {
                    var auto = OutageCredit.AutoResume(gap, settings.GetInt("outage_auto_resume", 1) != 0, settings.GetInt("outage_max_credit_minutes", 120));
                    store.AddInterruption(pcId, now - gap, auto ? now : null, "power_interruption");
                    audit.Write(null, pcId, "session.interrupted", $"{(int)gap.TotalSeconds}s not charged; {(auto ? "resumed automatically" : "paused, waiting for staff")}");
                }
            }
        }
        reg.MarkReady(pcId);
        await PushSyncAsync(pcId);
    }

    /// <summary>Called every second: ends sessions whose grace time has run out and locks the PC.</summary>
    public async Task TickAsync()
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var sid in store.OpenSessionIds())
        {
            try
            {
                var rec = store.Load(sid);
                // A PC that is offline or has not said hello yet may have lost power: its time is decided when it comes back, not now.
                if (!reg.IsReady(rec.PcId)) continue;
                if (SessionEngine.Evaluate(rec, now).Phase != SessionPhase.Expired) continue;
                EndedSession ended;
                lock (_gate) { if (store.LoadOpen(rec.PcId)?.Id == sid) ended = store.End(rec.PcId, "expired", now); else continue; }
                audit.Write(null, rec.PcId, "session.expired", $"session {sid}, amount {ended.AmountMinor}");
                await PushSyncAsync(rec.PcId);
                _ = commands.TrySendAsync(rec.PcId, CommandTypes.Lock, null);
            }
            catch (Exception ex) { log.LogError(ex, "Tick failed for session {Id}", sid); }
        }
    }
}

public sealed class SessionTicker(SessionService sessions, MaintenanceService maintenance, ILogger<SessionTicker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var t = new PeriodicTimer(TimeSpan.FromSeconds(1));
        while (await t.WaitForNextTickAsync(ct))
            try { await sessions.TickAsync(); await maintenance.TickAsync(); } catch (Exception ex) { log.LogError(ex, "Ticker error"); }
    }
}
