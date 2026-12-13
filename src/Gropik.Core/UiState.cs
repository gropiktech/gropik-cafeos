using System.Text.Json;
using System.Text.Json.Serialization;

namespace Gropik.Core;

public enum UiPhase { None, Active, Paused, Grace, Expired, Maintenance }

/// <summary>Everything the Launcher needs to draw. The agent computes it; the Launcher never decides anything.</summary>
public sealed record UiState(bool Locked, string PcName, UiPhase Phase, SessionMode? Mode, long? SecondsLeft, long? ElapsedSeconds, bool Warning, bool OfflineFree = false);

/// <summary>One line of JSON per message on the agent-to-launcher pipe.</summary>
public sealed record PipeMsg(string Type, UiState? State, string? Text, RemoteCmd? Remote = null);

public static class PipeJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
}

public static class UiStateBuilder
{
    /// <summary>Pure function: last server sync + current server time gives what to show right now.</summary>
    public static UiState Build(SessionSync? sync, DateTimeOffset now, bool locked, string pcName, bool offlineFree = false) =>
        BuildCore(sync, now, locked, pcName) with { OfflineFree = offlineFree };

    static UiState BuildCore(SessionSync? sync, DateTimeOffset now, bool locked, string pcName)
    {
        UiState None() => new(locked, pcName, UiPhase.None, null, null, null, false);
        if (sync?.MaintenanceEndsAt is { } m && m > now)
            return new(locked, pcName, UiPhase.Maintenance, null, (long)Math.Ceiling((m - now).TotalSeconds), null, false);
        if (sync?.SessionId is null || sync.Mode is null) return None();

        var paused = sync.Phase == SessionPhase.Paused;
        if (sync.Mode == SessionMode.Open)
        {
            var since = paused ? 0 : Math.Max(0, (long)(now - sync.ServerTime).TotalSeconds);
            return new(locked, pcName, paused ? UiPhase.Paused : UiPhase.Active, sync.Mode, null, (sync.ElapsedSeconds ?? 0) + since, false);
        }

        if (paused) return new(locked, pcName, UiPhase.Paused, sync.Mode, Math.Max(0, sync.RemainingSeconds ?? 0), null, false);
        if (sync.ActiveEndsAt is not { } end || sync.GraceEndsAt is not { } graceEnd) return None();

        var rem = (end - now).TotalSeconds;
        if (rem > 0)
        {
            var s = (long)Math.Ceiling(rem);
            return new(locked, pcName, UiPhase.Active, sync.Mode, s, null, s <= sync.WarnMinutes * 60L);
        }
        var g = (graceEnd - now).TotalSeconds;
        if (g > 0) return new(locked, pcName, UiPhase.Grace, sync.Mode, (long)Math.Ceiling(g), null, false);
        return new(locked, pcName, UiPhase.Expired, sync.Mode, 0, null, false);
    }
}
