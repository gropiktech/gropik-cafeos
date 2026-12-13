using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Gropik.Core;
using Microsoft.AspNetCore.SignalR;

namespace Gropik.Server;

/// <summary>
/// Connects one dashboard viewer (WebSocket) to one PC's agent (SignalR) for remote view and control.
/// Rules: one session per PC; signed-in staff only; control is off until the viewer turns it on; every start, control change
/// and end is audited (keystrokes are never logged); input is validated here before it goes anywhere; sessions end by themselves
/// after 2 hours or when either side disconnects.
/// </summary>
public sealed class RemoteBroker(IHubContext<AgentHub> hub, PcRegistry reg, Audit audit, ILogger<RemoteBroker> log)
{
    sealed class Sess
    {
        public Guid Id = Guid.NewGuid();
        public long PcId; public StaffUser Staff = null!; public WebSocket Ws = null!;
        public bool Control; public int Ended;
        public DateTimeOffset Started = DateTimeOffset.UtcNow;
        public readonly SemaphoreSlim Write = new(1, 1);
        public readonly TaskCompletionSource<(bool ok, string? error)> Ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly CancellationTokenSource Cts = new(TimeSpan.FromHours(2));
    }

    readonly ConcurrentDictionary<long, Sess> _byPc = new();

    static Task SendText(Sess s, object msg, CancellationToken ct)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(msg, PipeJson.Options);
        return Locked(s, () => s.Ws.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, ct));
    }

    static async Task Locked(Sess s, Func<Task> send)
    {
        await s.Write.WaitAsync();
        try { if (s.Ws.State == WebSocketState.Open) await send(); } finally { s.Write.Release(); }
    }

    public async Task RunViewerAsync(WebSocket ws, long pcId, StaffUser staff, bool wantControl, int maxWidth)
    {
        var s = new Sess { PcId = pcId, Staff = staff, Ws = ws };
        var ct = s.Cts.Token;
        string? fail = null;

        if (!reg.Exists(pcId)) fail = "PC not found.";
        else if (reg.ConnectionOf(pcId) is not { } conn) fail = "This PC is offline.";
        else if (!_byPc.TryAdd(pcId, s)) fail = _byPc.TryGetValue(pcId, out var other) ? $"{other.Staff.DisplayName} is already viewing this PC." : "Another session is starting. Try again.";
        else
        {
            await hub.Clients.Client(conn).SendAsync("RemoteStart", s.Id, staff.DisplayName, Math.Clamp(maxWidth, 320, 1920), ct);
            var done = await Task.WhenAny(s.Ready.Task, Task.Delay(8000, ct));
            var res = done == s.Ready.Task ? s.Ready.Task.Result : (false, "The PC did not answer.");
            if (!res.Item1) { fail = res.Item2 ?? "Could not start."; _byPc.TryRemove(new KeyValuePair<long, Sess>(pcId, s)); await TellPc(pcId, s, stop: true); }
        }

        if (fail is not null)
        {
            try { await SendText(s, new { type = "status", text = fail, error = true }, CancellationToken.None); } catch { }
            await CloseAsync(ws, fail);
            return;
        }

        audit.Write(staff.Id, pcId, "remote.start", wantControl ? "view + control" : "view only");
        try
        {
            await SendText(s, new { type = "status", text = "Connected", control = false }, ct);
            if (wantControl) await SetControl(s, true);
            await ReadLoop(s, ct);
        }
        catch (OperationCanceledException) { }
        catch (WebSocketException) { }
        finally { await EndAsync(s, ct.IsCancellationRequested ? "time_limit" : "viewer_closed"); }
    }

    async Task ReadLoop(Sess s, CancellationToken ct)
    {
        var buf = new byte[1024];
        while (s.Ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
        {
            var r = await s.Ws.ReceiveAsync(new ArraySegment<byte>(buf), ct);
            if (r.MessageType == WebSocketMessageType.Close) return;
            if (r.MessageType != WebSocketMessageType.Text || !r.EndOfMessage) return;     // viewer messages are tiny single text frames
            RemoteInput? input;
            try { input = JsonSerializer.Deserialize<RemoteInput>(Encoding.UTF8.GetString(buf, 0, r.Count), PipeJson.Options); } catch (JsonException) { continue; }
            if (!RemoteRules.IsValid(input)) continue;
            if (input!.T == "c") { await SetControl(s, input.Down); continue; }
            if (input.T is "a" or "q")                                                      // "frame drawn" and quality choice: always allowed, never input
            {
                if (reg.ConnectionOf(s.PcId) is { } c2) await hub.Clients.Client(c2).SendAsync("RemoteInput", s.Id, input, ct);
                continue;
            }
            if (!s.Control) continue;                                                       // view-only: input is dropped here
            if (reg.ConnectionOf(s.PcId) is { } conn) await hub.Clients.Client(conn).SendAsync("RemoteInput", s.Id, input, ct);
        }
    }

    async Task SetControl(Sess s, bool on)
    {
        if (s.Control == on) return;
        s.Control = on;
        if (reg.ConnectionOf(s.PcId) is { } conn) await hub.Clients.Client(conn).SendAsync("RemoteControl", s.Id, on);
        audit.Write(s.Staff.Id, s.PcId, on ? "remote.control_on" : "remote.control_off");
        await SendText(s, new { type = "status", text = on ? "Control is ON" : "View only", control = on }, CancellationToken.None);
    }

    // ---- called by the agent's hub connection ----
    public void OnStarted(long pcId, Guid id, bool ok, string? error)
    {
        if (_byPc.TryGetValue(pcId, out var s) && s.Id == id) s.Ready.TrySetResult((ok, error));
    }

    /// <summary>The video channel of a PC announces itself. Only the PC with the live session may attach.</summary>
    public bool AttachSource(long pcId, Guid sessionId) => _byPc.TryGetValue(pcId, out var s) && s.Id == sessionId && s.Ws.State == WebSocketState.Open;

    /// <summary>
    /// One video frame from the PC, forwarded to the viewer after a strict format check. It waits for the viewer's socket instead of
    /// dropping the frame: that wait is the backpressure that reaches the PC, which then slows down. (Frames carry only the changed
    /// screen blocks, so dropping one would leave the viewer's picture wrong.) Returns false when the channel should be closed.
    /// </summary>
    public async Task<bool> OnFramePacket(long pcId, Guid id, byte[] data)
    {
        if (!_byPc.TryGetValue(pcId, out var s) || s.Id != id || s.Ws.State != WebSocketState.Open) return false;
        if (data.Length > RemoteRules.MaxFrameBytes || !FramePacket.TryRead(data, out _, out _)) return false;
        try
        {
            await s.Write.WaitAsync(s.Cts.Token);
            try { if (s.Ws.State != WebSocketState.Open) return false; await s.Ws.SendAsync(new ArraySegment<byte>(data), WebSocketMessageType.Binary, true, s.Cts.Token); }
            finally { s.Write.Release(); }
            return true;
        }
        catch { return false; }                                                             // the read loop notices a dead socket and ends the session
    }

    public Task OnPcOffline(long pcId) => _byPc.TryGetValue(pcId, out var s) ? EndAsync(s, "pc_disconnected") : Task.CompletedTask;

    async Task EndAsync(Sess s, string reason)
    {
        if (Interlocked.Exchange(ref s.Ended, 1) == 1) return;
        _byPc.TryRemove(new KeyValuePair<long, Sess>(s.PcId, s));
        await TellPc(s.PcId, s, stop: true);
        audit.Write(s.Staff.Id, s.PcId, "remote.end", $"{reason}, {(int)(DateTimeOffset.UtcNow - s.Started).TotalSeconds}s");
        try { s.Cts.Cancel(); } catch { }
        await CloseAsync(s.Ws, reason == "pc_disconnected" ? "The PC disconnected." : "Session ended.");
    }

    async Task TellPc(long pcId, Sess s, bool stop)
    {
        if (stop && reg.ConnectionOf(pcId) is { } conn)
            try { await hub.Clients.Client(conn).SendAsync("RemoteStop", s.Id); } catch (Exception ex) { log.LogDebug(ex, "RemoteStop not delivered"); }
    }

    static async Task CloseAsync(WebSocket ws, string why)
    {
        try { if (ws.State is WebSocketState.Open or WebSocketState.CloseReceived) await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, why.Length > 100 ? why[..100] : why, CancellationToken.None); } catch { }
    }
}
