using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using Gropik.Core;

namespace Gropik.Agent;

/// <summary>
/// One-way named pipe from the agent (SYSTEM, session 0) to the Launcher (user session). One JSON line per message.
/// The Launcher can only listen: nothing it sends is ever read, so a user process cannot command the agent through this pipe.
/// </summary>
public sealed class UiBridge(ILogger<UiBridge> log) : BackgroundService
{
    public const string PipeName = "GropikLauncher";
    readonly object _l = new();
    readonly List<StreamWriter> _clients = new();
    string? _last;

    public int ClientCount { get { lock (_l) return _clients.Count; } }

    public void Publish(UiState s)
    {
        var line = JsonSerializer.Serialize(new PipeMsg("state", s, null), PipeJson.Options);
        lock (_l) _last = line;
        Broadcast(line);
    }

    public void SendRemote(RemoteCmd c) => Broadcast(JsonSerializer.Serialize(new PipeMsg("remote", null, null, c), PipeJson.Options));

    /// <summary>Returns how many launchers received it (0 means nobody could show it).</summary>
    public int SendMessage(string text) => Broadcast(JsonSerializer.Serialize(new PipeMsg("message", null, text), PipeJson.Options));

    int Broadcast(string line)
    {
        List<StreamWriter> snap; lock (_l) snap = _clients.ToList();
        var ok = 0;
        foreach (var w in snap)
        {
            try { lock (w) { w.WriteLine(line); w.Flush(); } ok++; }
            catch { Drop(w); }
        }
        return ok;
    }

    void Drop(StreamWriter w) { lock (_l) _clients.Remove(w); try { w.Dispose(); } catch { } }

    static NamedPipeServerStream Create()
    {
        var sec = new PipeSecurity();
        sec.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        sec.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        sec.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(PipeName, PipeDirection.Out, 4, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, sec);
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = Create();
                await pipe.WaitForConnectionAsync(ct);
                if (!PipePeer.IsLauncher(pipe)) { log.LogWarning("Rejected a pipe connection that is not the Launcher."); pipe.Dispose(); continue; }
                var w = new StreamWriter(pipe) { AutoFlush = false };
                string? last;
                lock (_l) { _clients.Add(w); last = _last; }
                log.LogInformation("Launcher connected.");
                if (last is not null) try { lock (w) { w.WriteLine(last); w.Flush(); } } catch { Drop(w); }
            }
            catch (OperationCanceledException) { pipe?.Dispose(); break; }
            catch (Exception ex)
            {
                log.LogError(ex, "Pipe error");
                pipe?.Dispose();
                try { await Task.Delay(1000, ct); } catch (OperationCanceledException) { break; }
            }
        }
    }
}
