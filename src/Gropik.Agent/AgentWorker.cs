using System.Diagnostics;
using System.Text.Json.Serialization;
using Gropik.Core;
using Microsoft.AspNetCore.SignalR.Client;

namespace Gropik.Agent;

public sealed class AgentWorker(AgentConfig cfg, CommandExecutor exec, LocalState state, LockCoordinator locker, UiBridge bridge, ServerLink link, RemoteBridge remote, SleepWatch sleep, ILogger<AgentWorker> log) : BackgroundService
{
    static readonly string RunId = Guid.NewGuid().ToString("N");   // new on every agent start: a different value means the PC restarted or lost power
    volatile bool _helloOk;

    async Task<bool> SendHelloAsync(HubConnection conn)
    {
        var slept = sleep.TakeSeconds();
        try { await conn.InvokeAsync("Hello", new HelloMsg(RunId, "0.1.0", Environment.MachineName, slept)); Interlocked.Increment(ref link.HelloEpoch); return true; }
        catch (Exception ex) { sleep.Add(slept); log.LogWarning("Hello failed: {Msg}", ex.Message); return false; }
    }

    sealed class Backoff : IRetryPolicy
    {
        public TimeSpan? NextRetryDelay(RetryContext c) => TimeSpan.FromSeconds(Math.Min(30, Math.Pow(2, Math.Min(c.PreviousRetryCount, 5))));
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        state.LoadFromDisk();
        locker.Reconcile(state);
        var key = cfg.Key;
        var conn = new HubConnectionBuilder()
            .WithUrl($"{cfg.ServerUrl}/hubs/agent", o =>
            {
                o.AccessTokenProvider = () => Task.FromResult<string?>($"{cfg.PcId}:{key}");
                o.HttpMessageHandlerFactory = _ => PinnedTls.Handler(cfg.Fingerprint);
                o.WebSocketConfiguration = ws => ws.RemoteCertificateValidationCallback = (_, cert, _, _) => PinnedTls.Matches(cfg.Fingerprint, cert);
            })
            .AddJsonProtocol(o => o.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter()))
            .WithAutomaticReconnect(new Backoff())
            .Build();
        link.Conn = conn;
        conn.Reconnecting += _ => { _helloOk = false; return Task.CompletedTask; };
        conn.Closed += _ => { _helloOk = false; return Task.CompletedTask; };
        conn.Reconnected += async _ => _helloOk = await SendHelloAsync(conn);

        conn.On<SessionSync>("Sync", s => { state.Apply(s); locker.OnSync(s); });
        conn.On<Guid, string, int>("RemoteStart", async (id, staff, width) =>
        {
            var r = await remote.StartAsync(id, staff, width);
            await link.ReportRemoteStartedAsync(id, r.Ok, r.Error);
        });
        conn.On<Guid>("RemoteStop", id => remote.Stop(id));
        conn.On<Guid, bool>("RemoteControl", (id, on) => remote.SetControl(id, on));
        conn.On<Guid, RemoteInput>("RemoteInput", (id, input) => remote.Input(id, input));
        conn.On<CommandMsg>("Command", async c =>
        {
            var result = await exec.RunAsync(c, state.ServerNow());
            await conn.InvokeAsync("CommandResult", result);
        });

        _ = Task.Run(() => GuardLoop(conn, ct), ct);
        _ = Task.Run(() => PublishLoop(ct), ct);

        var attempt = 0;
        while (!ct.IsCancellationRequested)
        {
            if (conn.State == HubConnectionState.Disconnected)
            {
                try { await conn.StartAsync(ct); attempt = 0; log.LogInformation("Connected to server."); _helloOk = await SendHelloAsync(conn); }
                catch (Exception ex)
                {
                    log.LogWarning("Server unreachable: {Msg}", ex.Message);
                    await Task.Delay(TimeSpan.FromSeconds(Math.Min(30, Math.Pow(2, Math.Min(attempt++, 5)))), ct);
                    continue;
                }
            }
            if (conn.State == HubConnectionState.Connected)
            {
                // Say hello first (and again after a sleep), then heartbeat: the server needs the hello to decide what to credit.
                if (!_helloOk || sleep.PendingSeconds > 5) _helloOk = await SendHelloAsync(conn);
                if (_helloOk) try { await conn.InvokeAsync("Heartbeat", new HeartbeatMsg("0.1.0", Environment.MachineName), ct); } catch { }
            }
            await Task.Delay(TimeSpan.FromSeconds(10), ct);
        }
    }

    /// <summary>Tells the Launcher what to draw, once a second.</summary>
    async Task PublishLoop(CancellationToken ct)
    {
        var name = string.IsNullOrWhiteSpace(cfg.PcName) ? Environment.MachineName : cfg.PcName;
        var n = 0;
        while (!ct.IsCancellationRequested)
        {
            if (++n % 5 == 0) state.PersistTick();
            try { bridge.Publish(UiStateBuilder.Build(state.Peek(), state.ServerNow(), locker.IsLocked, name, locker.OfflineFree)); }
            catch (Exception ex) { log.LogError(ex, "Publish error"); }
            try { await Task.Delay(1000, ct); } catch (OperationCanceledException) { break; }
        }
    }

    // ---- what to do when the server cannot be reached ----
    long _offlineSince = Stopwatch.GetTimestamp();     // when we lost the server (or started)
    long _freeStart, _netChecked; bool _freeActive, _netUp = true; int _freePending;

    /// <summary>
    /// While the server is unreachable: lock locally when paid time and grace, or a maintenance window, have run out. And, only if the owner
    /// switched it on in Settings, open the PC for free use once the server has been out of contact for the owner's number of minutes.
    /// The rules are the ones from the last time the server was reached, kept on disk, so they also work after a restart.
    /// </summary>
    async Task GuardLoop(HubConnection conn, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var online = conn.State == HubConnectionState.Connected && _helloOk;
                if (online) _offlineSince = 0; else if (_offlineSince == 0) _offlineSince = Stopwatch.GetTimestamp();
                if (Stopwatch.GetElapsedTime(_netChecked).TotalSeconds >= 5) { _netUp = Probe.NetworkUp(); _netChecked = Stopwatch.GetTimestamp(); }

                var p = state.Peek();
                var free = !online && p is { OfflineFreeUse: true } && _offlineSince != 0
                    && Stopwatch.GetElapsedTime(_offlineSince) >= TimeSpan.FromMinutes(Math.Max(1, p.OfflineAfterMinutes))
                    && (!p.OfflineNeedsNetwork || _netUp);                         // unplugging the cable must not earn free time
                if (free && !_freeActive) { _freeActive = true; _freeStart = Stopwatch.GetTimestamp(); }
                else if (!free && _freeActive) { _freeActive = false; Interlocked.Add(ref _freePending, (int)Stopwatch.GetElapsedTime(_freeStart).TotalSeconds); }
                locker.SetOfflineFreeUse(free, p?.OfflineReturnSeconds ?? 60);

                if (online && Volatile.Read(ref _freePending) > 0)                  // tell the server how long it was, for the audit log
                {
                    var n = Interlocked.Exchange(ref _freePending, 0);
                    try { await conn.InvokeAsync("FreeUse", n, ct); } catch { Interlocked.Add(ref _freePending, n); }
                }
                if (!online && !free && (state.GraceExpired() || state.MaintenanceExpired()) && !locker.IsLocked)
                    await locker.LockAsync();
            }
            catch (Exception ex) { log.LogError(ex, "Guard loop error"); }
            try { await Task.Delay(1000, ct); } catch (OperationCanceledException) { break; }
        }
    }
}
