using System.Security.Cryptography;
using System.Text;

namespace Gropik.Core;

/// <summary>Pushed to an agent on connect and after every session change.</summary>
public sealed record SessionSync(
    long? SessionId, SessionPhase? Phase, SessionMode? Mode,
    DateTimeOffset? ActiveEndsAt, DateTimeOffset? GraceEndsAt, DateTimeOffset ServerTime,
    long? ElapsedSeconds = null, long? RemainingSeconds = null, int WarnMinutes = 5, DateTimeOffset? MaintenanceEndsAt = null,
    bool OfflineFreeUse = false, int OfflineAfterMinutes = 5, int OfflineReturnSeconds = 60, bool OfflineNeedsNetwork = true);

public sealed record CommandMsg(Guid Id, string Type, string? Arg, DateTimeOffset IssuedAt, DateTimeOffset ExpiresAt, string Signature);
public sealed record CommandResultMsg(Guid Id, bool Ok, string? Error, string? Output = null, int? ExitCode = null);
public sealed record HeartbeatMsg(string AgentVersion, string MachineName);

/// <summary>Sent by the agent right after every (re)connect. RunId changes whenever the agent starts, which means the PC restarted or lost power.</summary>
public sealed record HelloMsg(string RunId, string AgentVersion, string MachineName, int SleptSeconds);

public static class CommandTypes
{
    public const string Lock = "lock", Unlock = "unlock", Restart = "restart", Shutdown = "shutdown", Message = "message", Logoff = "logoff";
    public const string Processes = "processes", KillProcess = "kill_process", ExecCmd = "exec_cmd", ExecPs = "exec_ps";
    /// <summary>The simple buttons any signed-in staff member may press.</summary>
    public static readonly string[] Basic = { Lock, Unlock, Restart, Shutdown, Message, Logoff };
    /// <summary>Everything the agent understands. The tools (processes, kill, exec) have their own endpoints and their own permission checks.</summary>
    public static readonly string[] All = { Lock, Unlock, Restart, Shutdown, Message, Logoff, Processes, KillProcess, ExecCmd, ExecPs };
}

public static class CommandSigner
{
    /// <summary>Secret = SHA-256 of the PC's key string. Server stores the hash; agent derives it from its key.</summary>
    public static byte[] SecretFromKey(string key) => SHA256.HashData(Encoding.UTF8.GetBytes(key));

    public static string Sign(byte[] secret, CommandMsg c)
    {
        var data = $"{c.Id:N}|{c.Type}|{c.Arg}|{c.IssuedAt.ToUnixTimeMilliseconds()}|{c.ExpiresAt.ToUnixTimeMilliseconds()}";
        return Convert.ToHexString(HMACSHA256.HashData(secret, Encoding.UTF8.GetBytes(data)));
    }

    public static bool Verify(byte[] secret, CommandMsg c) =>
        CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Sign(secret, c)), Encoding.ASCII.GetBytes(c.Signature ?? ""));
}
