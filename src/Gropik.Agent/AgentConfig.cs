using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Gropik.Core;

namespace Gropik.Agent;

/// <summary>Stored in %ProgramData%\Gropik\agent.json. The PC key is protected with DPAPI (machine scope).</summary>
public sealed class AgentConfig
{
    public string ServerUrl { get; set; } = "";
    public long PcId { get; set; }
    public string ProtectedKey { get; set; } = "";
    public string PcName { get; set; } = "";
    /// <summary>SHA-256 of the server certificate confirmed at pairing. The agent refuses any other certificate.</summary>
    public string Fingerprint { get; set; } = "";

    public static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Gropik");
    static string PathFile => Path.Combine(Dir, "agent.json");

    public string Key => Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(ProtectedKey), null, DataProtectionScope.LocalMachine));

    public static AgentConfig Create(string server, long pcId, string key, string pcName, string fingerprint) => new()
    {
        ServerUrl = server.TrimEnd('/'), PcId = pcId, PcName = pcName, Fingerprint = fingerprint,
        ProtectedKey = Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(key), null, DataProtectionScope.LocalMachine))
    };

    /// <summary>Only SYSTEM and administrators may read this folder (it holds the PC key, lock state and session state).</summary>
    public static void EnsureSecureDir() => FolderSecurity.LockDown(Dir);

    public void Save()
    {
        EnsureSecureDir();
        File.WriteAllText(PathFile, JsonSerializer.Serialize(this));
    }

    public static AgentConfig? Load() => File.Exists(PathFile) ? JsonSerializer.Deserialize<AgentConfig>(File.ReadAllText(PathFile)) : null;
}
