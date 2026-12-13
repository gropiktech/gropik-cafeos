using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace Gropik.Agent;

/// <summary>
/// The video channel from this PC to the server: one binary WebSocket per remote session, separate from the control connection so video can
/// never hold up commands. Same trust rules as the control link: TLS pinned to the server certificate fingerprint, authenticated with this PC's key.
/// </summary>
public sealed class FrameUplink(AgentConfig cfg, ILogger<FrameUplink> log)
{
    ClientWebSocket? _ws;

    public async Task<bool> ConnectAsync(Guid session, CancellationToken ct)
    {
        await CloseAsync();
        var ws = new ClientWebSocket();
        ws.Options.RemoteCertificateValidationCallback = (_, cert, _, _) => PinnedTls.Matches(cfg.Fingerprint, cert);
        try
        {
            var url = new Uri(cfg.ServerUrl.Replace("https://", "wss://", StringComparison.OrdinalIgnoreCase) + "/ws/frames");
            await ws.ConnectAsync(url, ct);
            var hello = JsonSerializer.SerializeToUtf8Bytes(new { pc = cfg.PcId, key = cfg.Key, session });
            await ws.SendAsync(new ArraySegment<byte>(hello), WebSocketMessageType.Text, true, ct);
            var buf = new byte[16];
            var r = await ws.ReceiveAsync(new ArraySegment<byte>(buf), ct);
            if (r.MessageType != WebSocketMessageType.Text || Encoding.ASCII.GetString(buf, 0, r.Count) != "ok") { ws.Dispose(); return false; }
            _ws = ws;
            return true;
        }
        catch (Exception ex) { log.LogWarning("Video channel failed: {Msg}", ex.Message); ws.Dispose(); return false; }
    }

    /// <summary>Waits until the server has taken the frame: this is the backpressure that keeps latency low.</summary>
    public Task SendAsync(byte[] frame, CancellationToken ct)
    {
        var ws = _ws ?? throw new InvalidOperationException("The video channel is not open.");
        return ws.SendAsync(new ArraySegment<byte>(frame), WebSocketMessageType.Binary, true, ct);
    }

    public async Task CloseAsync()
    {
        var ws = Interlocked.Exchange(ref _ws, null);
        if (ws is null) return;
        try { if (ws.State == WebSocketState.Open) await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", CancellationToken.None); } catch { }
        ws.Dispose();
    }
}
