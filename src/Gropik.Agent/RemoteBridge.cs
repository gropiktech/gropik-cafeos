using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using Gropik.Core;

namespace Gropik.Agent;

public sealed record RemoteStartResult(bool Ok, string? Error);

/// <summary>
/// Agent side of remote view/control. The server decides who may start a session; the agent only relays:
/// control messages go to the Launcher (which captures and injects inside the user's desktop), and video frames
/// come back over a local pipe and go to the server over the video channel. Frames are accepted only from the real Launcher
/// and only while a session is active. Nothing is dropped here: if the server is slow, the pipe fills and the Launcher waits.
/// </summary>
public sealed class RemoteBridge(UiBridge ui, FrameUplink uplink, ILogger<RemoteBridge> log) : BackgroundService
{
    public const string FramePipe = "GropikRemoteFrames";
    readonly object _l = new();
    Guid _active;
    TaskCompletionSource? _pipeReady, _uplinkReady;

    public async Task<RemoteStartResult> StartAsync(Guid id, string staff, int maxWidth)
    {
        if (ui.ClientCount == 0) return new(false, "The lock screen app is not running on this PC, so it cannot be viewed.");
        TaskCompletionSource pipe, up;
        lock (_l)
        {
            if (_active != Guid.Empty) ui.SendRemote(new RemoteCmd("stop", _active));
            _active = id;
            pipe = _pipeReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
            up = _uplinkReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        ui.SendRemote(new RemoteCmd("start", id, staff.Length > 40 ? staff[..40] : staff, Math.Clamp(maxWidth, 320, 3840)));
        if (await Task.WhenAny(pipe.Task, Task.Delay(4000)) != pipe.Task) { Stop(id); return new(false, "The screen capture did not start in time."); }
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        if (!await uplink.ConnectAsync(id, cts.Token)) { Stop(id); return new(false, "Could not open the video channel to the server."); }
        up.TrySetResult();
        return new(true, null);
    }

    public void Stop(Guid id)
    {
        lock (_l) { if (_active != id) return; _active = Guid.Empty; }
        ui.SendRemote(new RemoteCmd("stop", id));
        _ = uplink.CloseAsync();
    }

    public void SetControl(Guid id, bool on) { lock (_l) if (_active != id) return; ui.SendRemote(new RemoteCmd("control", id, Control: on)); }

    public void Input(Guid id, RemoteInput input)
    {
        lock (_l) if (_active != id) return;
        if (RemoteRules.IsValid(input)) ui.SendRemote(new RemoteCmd("input", id, Input: input));
    }

    static NamedPipeServerStream Create()
    {
        var sec = new PipeSecurity();
        sec.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        sec.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        sec.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(FramePipe, PipeDirection.In, 2, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, sec);
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var pipe = Create();
                await pipe.WaitForConnectionAsync(ct);
                Guid id; TaskCompletionSource? ready, up;
                lock (_l) { id = _active; ready = _pipeReady; up = _uplinkReady; }
                if (id == Guid.Empty || !PipePeer.IsLauncher(pipe)) { log.LogWarning("Rejected a frame connection (no session, or not the Launcher)."); continue; }
                ready?.TrySetResult();
                if (up is not null && await Task.WhenAny(up.Task, Task.Delay(8000, ct)) != up.Task) { Stop(id); continue; }   // the video channel never opened
                await ReadFramesAsync(pipe, id, ct);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                log.LogWarning("Remote frame pipe: {Msg}", ex.Message);
                try { await Task.Delay(500, ct); } catch (OperationCanceledException) { break; }
            }
        }
    }

    async Task ReadFramesAsync(NamedPipeServerStream pipe, Guid id, CancellationToken ct)
    {
        var lenBuf = new byte[4];
        try
        {
            while (!ct.IsCancellationRequested)
            {
                try { await pipe.ReadExactlyAsync(lenBuf, ct); } catch (EndOfStreamException) { return; }
                var len = BitConverter.ToInt32(lenBuf);
                if (len < 1 || len > RemoteRules.MaxFrameBytes) return;      // protocol violation: drop the connection
                var data = new byte[len];
                try { await pipe.ReadExactlyAsync(data, ct); } catch (EndOfStreamException) { return; }
                lock (_l) if (_active != id) return;
                await uplink.SendAsync(data, ct);                            // waits for the server: that wait is the flow control
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { log.LogWarning("Video channel lost: {Msg}", ex.Message); Stop(id); }
    }
}
