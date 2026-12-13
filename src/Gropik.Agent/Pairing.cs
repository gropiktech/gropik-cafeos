using System.Net.NetworkInformation;
using System.Net.Http.Json;
using System.Text.Json;
using Gropik.Core;

namespace Gropik.Agent;

/// <summary>
/// Automatic: GropikAgent.exe pair --code 1234-5678 --name PC-01
/// Manual:    GropikAgent.exe pair --server https://192.168.1.10:5443 --code 1234-5678 --name PC-01 [--fingerprint AB:CD:...]
/// Two checks protect pairing: the one-time code (proves you are allowed to add a PC) and the server certificate
/// fingerprint (proves this really is your server). You confirm the fingerprint against the dashboard, or pass it with
/// --fingerprint. --yes only skips the prompt when --fingerprint is given. Run as Administrator.
/// </summary>
public static class Pairing
{
    public static async Task<int> RunAsync(string[] args)
    {
        string? Get(string n) { var i = Array.IndexOf(args, n); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
        var server = Get("--server"); var code = Get("--code"); var name = Get("--name"); var yes = args.Contains("--yes");
        var expectedFp = Get("--fingerprint"); string? label = null;
        if (code is null || name is null)
        {
            Console.Error.WriteLine("Usage: GropikAgent.exe pair --code <1234-5678> --name <PC name> [--server <https://ip:5443>] [--fingerprint <AB:CD:..>] [--yes]");
            return 2;
        }
        if (yes && expectedFp is null) { Console.Error.WriteLine("--yes needs --fingerprint (the server fingerprint shown in the dashboard)."); return 2; }

        if (server is null)
        {
            Console.WriteLine("Looking for a Gropik server on the local network...");
            var found = await Discovery.FindAsync(TimeSpan.FromSeconds(3));
            if (found.Count == 0)
            {
                Console.Error.WriteLine("No server found. Check that the server PC is on the same network and the firewall allows UDP 5081,");
                Console.Error.WriteLine("or pair manually with --server https://<server-ip>:5443 (shown in the dashboard under Settings).");
                return 1;
            }
            FoundServer pick;
            if (found.Count == 1) pick = found[0];
            else
            {
                for (var i = 0; i < found.Count; i++) Console.WriteLine($"  {i + 1}. {found[i].Name} at {found[i].Url}");
                Console.Write("Choose a server number: ");
                if (!int.TryParse(Console.ReadLine(), out var n) || n < 1 || n > found.Count) { Console.Error.WriteLine("Cancelled."); return 1; }
                pick = found[n - 1];
            }
            server = pick.Url; label = pick.Name;
            expectedFp ??= pick.Fingerprint;      // only a claim from the network until the person confirms it below
        }

        if (!server.Contains("://")) server = "https://" + server;
        if (!server.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) { Console.Error.WriteLine("Only https:// servers are supported."); return 2; }
        server = server.TrimEnd('/');

        string actual;
        try { actual = await ProbeFingerprintAsync(server) ?? throw new InvalidOperationException("The server did not present a certificate."); }
        catch (Exception ex) { Console.Error.WriteLine($"Could not reach the server: {ex.Message}"); return 1; }

        var userGaveFp = Get("--fingerprint") is not null;
        if (!string.IsNullOrEmpty(expectedFp) && !CertFingerprint.Same(expectedFp, actual))
        {
            Console.Error.WriteLine("The server's certificate does not match the expected fingerprint. This may not be your server. Stopping.");
            Console.Error.WriteLine($"  Expected: {CertFingerprint.Pretty(expectedFp)}\n  Got:      {CertFingerprint.Pretty(actual)}");
            return 1;
        }
        if (!(userGaveFp && !string.IsNullOrEmpty(expectedFp)))   // fingerprint supplied by the person and matching = already verified
        {
            Console.WriteLine($"Server{(label is null ? "" : $" '{label}'")}: {server}");
            Console.WriteLine($"Certificate fingerprint: {CertFingerprint.Pretty(actual)}");
            Console.WriteLine("Compare it with the fingerprint in the dashboard (Settings). Only continue if they are identical.");
            Console.Write("Pair with this server? [y/N] ");
            if (!string.Equals(Console.ReadLine()?.Trim(), "y", StringComparison.OrdinalIgnoreCase)) { Console.Error.WriteLine("Cancelled."); return 1; }
        }

        var mac = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .Select(n => n.GetPhysicalAddress().ToString()).FirstOrDefault(m => m.Length == 12);

        using var http = new HttpClient(PinnedTls.Handler(actual)) { Timeout = TimeSpan.FromSeconds(15) };
        try
        {
            var res = await http.PostAsJsonAsync($"{server}/api/agent/pair", new { code, name, mac });
            var body = await res.Content.ReadAsStringAsync();
            if (!res.IsSuccessStatusCode) { Console.Error.WriteLine($"Pairing failed: {body}"); return 1; }
            using var doc = JsonDocument.Parse(body);
            AgentConfig.Create(server, doc.RootElement.GetProperty("pcId").GetInt64(), doc.RootElement.GetProperty("key").GetString()!, name, actual).Save();
            Console.WriteLine($"Paired as '{name}' with {server}. Now start the GropikAgent service.");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine($"Pairing failed: {ex.Message}"); return 1; }
    }

    /// <summary>Connects once, accepting any certificate, only to read its fingerprint. Nothing secret is sent on this connection.</summary>
    static async Task<string?> ProbeFingerprintAsync(string server)
    {
        string? seen = null;
        var handler = new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, cert, _, _) => { seen = cert is null ? null : CertFingerprint.FromRaw(cert.GetRawCertData()); return true; } };
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
        try { using var _ = await http.GetAsync(server + "/"); }
        catch { if (seen is null) throw; }
        return seen;
    }
}
