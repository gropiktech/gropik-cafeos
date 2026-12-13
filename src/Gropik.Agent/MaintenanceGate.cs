using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using Gropik.Core;

namespace Gropik.Agent;

/// <summary>
/// Receives "staff unlock" requests from the Launcher's lock screen and forwards them to the server, which checks the
/// PIN, rate-limits, audits and decides. The agent never decides anything here and never stores or logs the PIN.
/// Requests are handled one at a time, at most one per second.
/// </summary>
public sealed class MaintenanceGate(ServerLink link, ILogger<MaintenanceGate> log) : BackgroundService
{
    public const string PipeName = "GropikLauncherCmd";
    DateTime _last = DateTime.MinValue;

    static NamedPipeServerStream Create()
    {
        var sec = new PipeSecurity();
        sec.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        sec.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        sec.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(PipeName, PipeDirection.InOut, 4, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, sec);
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var pipe = Create();
                await pipe.WaitForConnectionAsync(ct);
                if (!PipePeer.IsLauncher(pipe)) { log.LogWarning("Rejected a staff-unlock request that did not come from the Launcher."); continue; }
                await HandleAsync(pipe, ct);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                log.LogWarning("Staff unlock pipe error: {Msg}", ex.Message);
                try { await Task.Delay(500, ct); } catch (OperationCanceledException) { break; }
            }
        }
    }

    async Task HandleAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(20));
        using var reader = new StreamReader(pipe);
        using var writer = new StreamWriter(pipe) { AutoFlush = true };

        async Task Reply(MaintenanceResult r) => await writer.WriteLineAsync(JsonSerializer.Serialize(r, PipeJson.Options));

        var line = await reader.ReadLineAsync(cts.Token);
        if (line is null || line.Length > 1024) { await Reply(new(false, "Invalid request.", null)); return; }
        if (DateTime.UtcNow - _last < TimeSpan.FromSeconds(1)) { await Reply(new(false, "Too fast. Try again in a moment.", null)); return; }
        _last = DateTime.UtcNow;

        MaintenanceRequest? req = null;
        try { req = JsonSerializer.Deserialize<MaintenanceRequest>(line, PipeJson.Options); } catch (JsonException) { }
        if (req is null || req.Username is null || req.Pin is null || req.Reason is null
            || req.Username.Length > 40 || req.Pin.Length > 32 || req.Reason.Length > 200)
        { await Reply(new(false, "Invalid request.", null)); return; }

        await Reply(await link.RequestMaintenanceAsync(req, cts.Token));
    }
}
