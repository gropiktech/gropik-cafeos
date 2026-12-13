using Gropik.Core;
using Microsoft.AspNetCore.SignalR.Client;

namespace Gropik.Agent;

/// <summary>Holds the live server connection so other parts of the agent (the staff-unlock gate) can call the server.</summary>
public sealed class ServerLink
{
    public HubConnection? Conn { get; set; }
    /// <summary>Goes up every time hello succeeds. The telemetry sender uses it to send fresh hardware details after each reconnect.</summary>
    public int HelloEpoch;

    public async Task ReportRemoteStartedAsync(Guid sessionId, bool ok, string? error)
    {
        var c = Conn;
        if (c is not null && c.State == HubConnectionState.Connected) await c.InvokeAsync("RemoteStarted", sessionId, ok, error);
    }

    public async Task<MaintenanceResult> RequestMaintenanceAsync(MaintenanceRequest r, CancellationToken ct)
    {
        var c = Conn;
        if (c is null || c.State != HubConnectionState.Connected)
            return new(false, "The server is not reachable. Staff unlock needs the server.", null);
        try { return await c.InvokeAsync<MaintenanceResult>("RequestMaintenance", r, ct); }
        catch (OperationCanceledException) { return new(false, "The server took too long to answer.", null); }
        catch (Exception) { return new(false, "The server could not process the request.", null); }
    }
}
