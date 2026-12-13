using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

/// <summary>One real server (in-memory host, temporary data folder, real SQLite) shared by every integration test.</summary>
public sealed class ServerFixture : WebApplicationFactory<Program>
{
    public string Dir { get; } = Path.Combine(Path.GetTempPath(), "gropik-test-" + Guid.NewGuid().ToString("N"));
    string? _ownerPw;

    public ServerFixture()
    {
        Directory.CreateDirectory(Dir);
        // Program reads these before the host is built, so they must be environment variables.
        Environment.SetEnvironmentVariable("Gropik__DataDir", Dir);
        Environment.SetEnvironmentVariable("Gropik__Discovery__Enabled", "false");
    }

    public string OwnerPassword => _ownerPw ??= File.ReadAllLines(Path.Combine(Dir, "first-run-owner.txt"))
        .First(l => l.StartsWith("password:")).Split(':', 2)[1].Trim();

    public async Task<HttpClient> SignedIn(string user = "owner", string? password = null)
    {
        var http = CreateClient();
        _ = Services;                                  // make sure the host (and first-run owner) exists
        var r = await http.PostAsJsonAsync("/api/auth/login", new { username = user, password = password ?? OwnerPassword });
        r.EnsureSuccessStatusCode();
        var token = (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return http;
    }

    /// <summary>Creates a pairing code and pairs a new (offline) PC. Returns its id.</summary>
    public async Task<long> PairPc(HttpClient owner, string? name = null)
    {
        var code = (await (await owner.PostAsync("/api/pairing-codes", null)).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString();
        var r = await CreateClient().PostAsJsonAsync("/api/agent/pair", new { code, name = name ?? "PC-" + Guid.NewGuid().ToString("N")[..6] });
        r.EnsureSuccessStatusCode();
        return (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("pcId").GetInt64();
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        try { Directory.Delete(Dir, true); } catch { /* temp folder, best effort */ }
    }
}

[CollectionDefinition("server")]
public sealed class ServerCollection : ICollectionFixture<ServerFixture> { }
