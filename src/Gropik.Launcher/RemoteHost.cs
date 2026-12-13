using System.Diagnostics;
using System.IO.Pipes;
using System.Windows;
using Gropik.Core;

namespace Gropik.Launcher;

/// <summary>
/// Runs a remote session on this PC when the agent asks for one: shows a visible banner, captures the screen and sends video frames
/// to the agent, and (only while control is on) injects the staff member's input.
/// Latency control: at most 3 frames may be waiting for the viewer's "drawn" acknowledgement. When the viewer or the link is slow
/// the next picture is captured later, so it is always the newest one; the time each frame took also steers the picture quality.
/// </summary>
sealed class RemoteHost
{
    const int MaxInFlight = 3;
    readonly BannerWindow _banner = new();
    CancellationTokenSource? _cts;
    Guid _session; bool _control; string _staff = "";
    readonly object _l = new();
    readonly Queue<(uint seq, long ticks)> _inflight = new();
    QualityController _quality = new();

    public void Handle(RemoteCmd c)
    {
        switch (c.Action)
        {
            case "start": Start(c); break;
            case "stop": if (c.SessionId == _session) Stop(); break;
            case "control": if (c.SessionId == _session) { _control = c.Control; ShowBanner(); } break;
            case "input":
                if (c.SessionId != _session || c.Input is not { } i) break;
                if (i.T == "a") Acked((uint)i.Seq);
                else if (i.T == "q") lock (_l) _quality.SetMode(i.Code, DateTime.UtcNow);
                else if (_control) InputInjector.Apply(i);
                break;
        }
    }

    void Start(RemoteCmd c)
    {
        Stop();
        _session = c.SessionId; _control = false; _staff = string.IsNullOrWhiteSpace(c.Staff) ? "Staff" : c.Staff!;
        lock (_l) { _inflight.Clear(); _quality = new QualityController(); }
        _cts = new CancellationTokenSource();
        ShowBanner();
        var token = _cts.Token;
        _ = Task.Run(() => CaptureLoop(token));
    }

    public void Stop()
    {
        _cts?.Cancel(); _cts = null; _session = Guid.Empty; _control = false;
        _banner.Hide();
    }

    // Always visible while a session runs: customers can see when staff are looking at the screen.
    void ShowBanner() { _banner.Set(_control ? $"{_staff} is controlling this PC" : $"{_staff} is viewing this PC"); if (!_banner.IsVisible) _banner.Show(); }

    /// <summary>The viewer drew frame seq. Its round trip time steers the quality.</summary>
    void Acked(uint seq)
    {
        lock (_l)
        {
            while (_inflight.Count > 0 && _inflight.Peek().seq <= seq)
            {
                var (s, t) = _inflight.Dequeue();
                if (s == seq) _quality.OnAck(Stopwatch.GetElapsedTime(t).TotalMilliseconds, DateTime.UtcNow);
            }
        }
    }

    async Task CaptureLoop(CancellationToken ct)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", "GropikRemoteFrames", PipeDirection.Out);
            await pipe.ConnectAsync(3000, ct);
            var enc = new FrameEncoder();
            while (!ct.IsCancellationRequested)
            {
                var started = Stopwatch.GetTimestamp();

                // flow control: wait while the viewer is behind
                while (!ct.IsCancellationRequested)
                {
                    int waiting; double oldestMs;
                    lock (_l) { waiting = _inflight.Count; oldestMs = waiting > 0 ? Stopwatch.GetElapsedTime(_inflight.Peek().ticks).TotalMilliseconds : 0; }
                    if (waiting < MaxInFlight) break;
                    if (oldestMs > 1200) lock (_l) _quality.OnStall(DateTime.UtcNow);
                    await Task.Delay(4, ct);
                }

                QualityLevel level; int levelIndex, rtt;
                lock (_l) { level = _quality.Current; levelIndex = _quality.Level; rtt = _quality.RttMs; }
                var packet = enc.Next(level, (byte)levelIndex, rtt);
                if (packet is not null)
                {
                    lock (_l) _inflight.Enqueue((enc.LastSeq, Stopwatch.GetTimestamp()));
                    await pipe.WriteAsync(BitConverter.GetBytes(packet.Length), ct);
                    await pipe.WriteAsync(packet, ct);
                    await pipe.FlushAsync(ct);
                }

                var interval = TimeSpan.FromMilliseconds(1000.0 / level.Fps);
                if (enc.StillFor > TimeSpan.FromSeconds(1)) interval = TimeSpan.FromMilliseconds(200);   // nothing is moving: look less often
                var wait = interval - Stopwatch.GetElapsedTime(started);
                if (wait > TimeSpan.Zero) await Task.Delay(wait, ct);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception) { Application.Current?.Dispatcher.BeginInvoke(new Action(Stop)); }   // pipe broke or capture failed: end the session
    }
}
