using System.Windows;
using System.Windows.Threading;
using Gropik.Core;

namespace Gropik.Launcher;

/// <summary>Owns the windows and applies whatever the agent says. Fails closed: no agent means a locked screen.</summary>
sealed class UiHost(bool failOpen)
{
    static readonly TimeSpan AgentSilence = TimeSpan.FromSeconds(20);
    readonly CancellationTokenSource _cts = new();
    readonly PipeReader _pipe = new();
    LockWindow? _lock; OverlayWindow? _overlay; KeyboardBlocker? _keys; RemoteHost? _remote;
    UiState? _state;
    DateTime _lastContact = DateTime.UtcNow;
    bool _locked;

    public void Start()
    {
        _lock = new LockWindow(); _overlay = new OverlayWindow(); _keys = new KeyboardBlocker(); _remote = new RemoteHost();
        _pipe.Received += m => Dispatch(() => OnMessage(m));
        _pipe.ConnectionChanged += up => Dispatch(() => { if (!up) _remote!.Stop(); });   // agent gone: end any remote session
        _ = Task.Run(() => _pipe.RunAsync(_cts.Token));

        if (!failOpen) SetLocked(true, "Starting…");   // never show an unlocked desktop while we wait for the agent

        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        t.Tick += (_, _) => Tick();
        t.Start();
    }

    static void Dispatch(Action a) => Application.Current.Dispatcher.BeginInvoke(a);

    void OnMessage(PipeMsg m)
    {
        _lastContact = DateTime.UtcNow;
        if (m.Type == "state" && m.State is { } s) { _state = s; Apply(s); }
        else if (m.Type == "message" && !string.IsNullOrWhiteSpace(m.Text)) new ToastWindow(m.Text).Show();
        else if (m.Type == "remote" && m.Remote is { } rc) _remote!.Handle(rc);
    }

    void Apply(UiState s)
    {
        SetLocked(s.Locked, s.Phase switch
        {
            UiPhase.Paused => "Session paused. Please ask staff.",
            UiPhase.Expired => "Time is up. Please pay at the counter.",
            _ => "Pay at the counter to start a session."
        }, s.PcName);
        UpdateOverlay(s);
    }

    void SetLocked(bool locked, string sub, string? pc = null)
    {
        _locked = locked;
        _keys!.Active = locked;
        _lock!.Set(pc ?? Environment.MachineName, sub);
        if (locked) { _overlay!.Hide(); if (!_lock.IsVisible) _lock.Show(); _lock.Cover(); }
        else if (_lock.IsVisible) _lock.Hide();
    }

    void UpdateOverlay(UiState s)
    {
        if (s.OfflineFree && !s.Locked) { _overlay!.Set("Server not reachable", "Free use", Ui.Amber); if (!_overlay.IsVisible) _overlay.Show(); return; }
        if (s.Locked || s.Phase == UiPhase.None) { _overlay!.Hide(); return; }
        var (label, time, color) = s.Phase switch
        {
            UiPhase.Maintenance => ("Maintenance. Relocks in", Ui.Clock(s.SecondsLeft ?? 0), Ui.Amber),
            UiPhase.Grace => ("Grace time. Please wrap up", Ui.Clock(s.SecondsLeft ?? 0), Ui.Red),
            UiPhase.Paused => ("Paused", Ui.Clock(s.SecondsLeft ?? s.ElapsedSeconds ?? 0), Ui.Amber),
            _ when s.Mode == SessionMode.Open => ("Elapsed", Ui.Clock(s.ElapsedSeconds ?? 0), Ui.Green),
            _ when s.Warning => ("Time is running out", Ui.Clock(s.SecondsLeft ?? 0), Ui.Amber),
            _ => ("Time left", Ui.Clock(s.SecondsLeft ?? 0), Ui.Green),
        };
        _overlay!.Set(label, time, color);
        if (!_overlay.IsVisible) _overlay.Show();
    }

    void Tick()
    {
        if (_locked) _lock!.Cover();
        if (!failOpen && !_locked && DateTime.UtcNow - _lastContact > AgentSilence) SetLocked(true, "Waiting for the Gropik service…");
    }
}
