using Gropik.Core;
using Microsoft.AspNetCore.SignalR;

namespace Gropik.Server;

/// <summary>Agents connect with access_token = "pcId:key". Unauthenticated connections are dropped.</summary>
public sealed class AgentHub(PcRegistry reg, SessionService sessions, MaintenanceService maintenance, RemoteBroker remote, PcTelemetry telemetry, ILogger<AgentHub> log) : Hub
{
    public override async Task OnConnectedAsync()
    {
        var token = Context.GetHttpContext()?.Request.Query["access_token"].ToString() ?? "";
        if (!reg.TryAuthenticate(token, out var pcId)) { log.LogWarning("Rejected agent connection"); Context.Abort(); return; }
        Context.Items["pcId"] = pcId;
        reg.SetOnline(pcId, Context.ConnectionId);
        log.LogInformation("PC {Id} connected", pcId);
        await base.OnConnectedAsync();       // the first Sync is sent after Hello, once any outage credit has been applied
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        if (Context.Items["pcId"] is long id) { reg.SetOffline(id, Context.ConnectionId); telemetry.Forget(id); log.LogInformation("PC {Id} disconnected", id); _ = remote.OnPcOffline(id); }
        return base.OnDisconnectedAsync(exception);
    }

    // Details and live numbers are accepted only after hello, from the authenticated connection, and are cleaned before use.
    public Task SystemInfo(SystemInfoMsg m) { if (Context.Items["pcId"] is long id && reg.IsReady(id)) telemetry.SetInfo(id, m); return Task.CompletedTask; }
    public Task Live(LiveMsg m) { if (Context.Items["pcId"] is long id && reg.IsReady(id)) telemetry.SetLive(id, m); return Task.CompletedTask; }

    public Task FreeUse(int seconds) { if (Context.Items["pcId"] is long id && reg.IsReady(id)) sessions.RecordFreeUse(id, seconds); return Task.CompletedTask; }

    public Task Hello(HelloMsg m) => Context.Items["pcId"] is long id ? sessions.HelloAsync(id, m) : Task.CompletedTask;

    public Task Heartbeat(HeartbeatMsg m)
    {
        // Only count heartbeats after hello, otherwise a heartbeat could overwrite the evidence of an outage.
        if (Context.Items["pcId"] is long id && reg.IsReady(id)) reg.RecordAlive(id, null);
        return Task.CompletedTask;
    }

    public Task CommandResult(CommandResultMsg r)
    {
        if (Context.Items["pcId"] is long) reg.CompleteResult(r);
        return Task.CompletedTask;
    }

    /// <summary>Staff PIN unlock from the PC's lock screen. The pcId comes from the authenticated connection, never from the request.</summary>
    public Task<MaintenanceResult> RequestMaintenance(MaintenanceRequest r) =>
        Context.Items["pcId"] is long id ? maintenance.StartByPinAsync(id, r) : Task.FromResult(new MaintenanceResult(false, "Not authenticated.", null));

    // ---- remote view/control: the PC answers a start request and streams frames ----
    public Task RemoteStarted(Guid sessionId, bool ok, string? error)
    {
        if (Context.Items["pcId"] is long id) remote.OnStarted(id, sessionId, ok, error);
        return Task.CompletedTask;
    }
}
