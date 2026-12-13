using System.Diagnostics;
using Gropik.Core;

namespace Gropik.Agent;

/// <summary>Verifies and runs server commands. Rejects bad signatures, expired commands and replays.</summary>
public sealed class CommandExecutor(AgentConfig cfg, LockCoordinator locker, UiBridge bridge, ILogger<CommandExecutor> log)
{
    readonly Dictionary<Guid, DateTimeOffset> _seen = new();
    readonly byte[] _secret = CommandSigner.SecretFromKey(cfg.Key);

    public async Task<CommandResultMsg> RunAsync(CommandMsg c, DateTimeOffset serverNow)
    {
        if (!CommandSigner.Verify(_secret, c)) return Fail(c, "Bad signature.");
        if (serverNow > c.ExpiresAt) return Fail(c, "Command expired.");
        lock (_seen)
        {
            foreach (var k in _seen.Where(x => x.Value < serverNow.AddMinutes(-5)).Select(x => x.Key).ToList()) _seen.Remove(k);
            if (!_seen.TryAdd(c.Id, serverNow)) return Fail(c, "Replay rejected.");
        }
        log.LogInformation("Running command {Type}", c.Type);
        try
        {
            switch (c.Type)
            {
                case CommandTypes.Lock: { var (ok, e) = await locker.LockAsync(); return new(c.Id, ok, e); }
                case CommandTypes.Unlock: { var (ok, e) = await locker.UnlockAsync(); return new(c.Id, ok, e); }
                case CommandTypes.Restart: return Run(c, "shutdown.exe", "/r", "/t", "5", "/c", "Restart requested by Gropik CaféOS");
                case CommandTypes.Shutdown: return Run(c, "shutdown.exe", "/s", "/t", "5", "/c", "Shutdown requested by Gropik CaféOS");
                case CommandTypes.Message:
                    return bridge.SendMessage(c.Arg ?? "") > 0 ? new(c.Id, true, null)
                        : Fail(c, "The lock screen app is not running on this PC, so the message could not be shown.");
                case CommandTypes.Logoff:
                {
                    var session = Native.WTSGetActiveConsoleSessionId();
                    if (session == 0xFFFFFFFF) return Fail(c, "Nobody is signed in on this PC.");
                    return Probe.WTSLogoffSession(IntPtr.Zero, session, false) ? new(c.Id, true, null) : Fail(c, "Windows refused to sign the user out.");
                }
                case CommandTypes.Processes: return new(c.Id, true, null, await ProcessTools.ListJsonAsync());
                case CommandTypes.KillProcess:
                {
                    KillRequest? k = null;
                    try { k = System.Text.Json.JsonSerializer.Deserialize<KillRequest>(c.Arg ?? ""); } catch (System.Text.Json.JsonException) { }
                    if (k is null) return Fail(c, "Invalid request.");
                    var (ok, err) = ProcessTools.Kill(k);
                    return new(c.Id, ok, err);
                }
                case CommandTypes.ExecCmd: return await ShellRunner.RunAsync(c.Id, false, c.Arg);
                case CommandTypes.ExecPs: return await ShellRunner.RunAsync(c.Id, true, c.Arg);
                default: return Fail(c, "Unknown command.");
            }
        }
        catch (Exception ex) { log.LogError(ex, "Command failed"); return Fail(c, ex.Message); }
    }

    static CommandResultMsg Fail(CommandMsg c, string why) => new(c.Id, false, why);

    /// <summary>Arguments are passed as a list, never concatenated into a shell string.</summary>
    static CommandResultMsg Run(CommandMsg c, string exe, params string[] args)
    {
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException($"Could not start {exe}.");
        if (!p.WaitForExit(8000)) return new(c.Id, false, $"{exe} did not finish.");
        if (p.ExitCode != 0) return new(c.Id, false, $"{exe} failed (exit {p.ExitCode}): {p.StandardError.ReadToEnd().Trim()}");
        return new(c.Id, true, null);
    }
}
