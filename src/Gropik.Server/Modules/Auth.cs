using System.Security.Cryptography;
using System.Text;

namespace Gropik.Server;

public sealed record StaffUser(long Id, string Username, string DisplayName, string Role);
public sealed record LoginReq(string Username, string Password);

public sealed class Auth(Db db, Audit audit)
{
    const int Iterations = 210_000;
    readonly Dictionary<string, (int fails, DateTimeOffset until)> _fails = new();
    readonly Dictionary<string, (int fails, DateTimeOffset until)> _ipFails = new();
    readonly object _l = new();

    public static string Hash(string pw)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var h = Rfc2898DeriveBytes.Pbkdf2(pw, salt, Iterations, HashAlgorithmName.SHA256, 32);
        return $"pbkdf2${Iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(h)}";
    }

    public static bool VerifySecret(string pw, string stored)
    {
        var p = stored.Split('$');
        if (p.Length != 4 || p[0] != "pbkdf2") return false;
        var exp = Convert.FromBase64String(p[3]);
        var h = Rfc2898DeriveBytes.Pbkdf2(pw, Convert.FromBase64String(p[2]), int.Parse(p[1]), HashAlgorithmName.SHA256, exp.Length);
        return CryptographicOperations.FixedTimeEquals(h, exp);
    }

    static string Sha(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)));

    public object? Login(LoginReq r, string ip)
    {
        var key = (r.Username ?? "").Trim().ToLowerInvariant();
        lock (_l)
        {
            // Per account (5 tries) and per source address (20 tries per 10 minutes): slows guessing from one PC against many accounts.
            if (_fails.TryGetValue(key, out var f) && f.fails >= 5 && f.until > DateTimeOffset.UtcNow
                || _ipFails.TryGetValue(ip, out var g) && g.fails >= 20 && g.until > DateTimeOffset.UtcNow)
                throw new ApiException(429, "Too many failed attempts. Try again in a few minutes.");
        }

        using var c = db.Open();
        var u = c.Query("SELECT id,username,display_name,role,password_hash FROM staff WHERE username=$u AND active=1",
            x => (id: x.GetInt64(0), user: x.GetString(1), name: x.GetString(2), role: x.GetString(3), hash: x.GetString(4)), ("$u", key)).FirstOrDefault();

        if (u.hash is null || !VerifySecret(r.Password, u.hash))
        {
            lock (_l)
            {
                _fails.TryGetValue(key, out var f);
                _fails[key] = (f.fails + 1, DateTimeOffset.UtcNow.AddMinutes(5));
                _ipFails.TryGetValue(ip, out var g);
                _ipFails[ip] = (g.until > DateTimeOffset.UtcNow ? g.fails + 1 : 1, DateTimeOffset.UtcNow.AddMinutes(10));
                if (_ipFails.Count > 512) _ipFails.Clear();
            }
            audit.Write(null, null, "auth.login_failed", key);
            return null;
        }
        lock (_l) _fails.Remove(key);

        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).Replace('+', '-').Replace('/', '_').TrimEnd('=');
        var exp = DateTimeOffset.UtcNow.AddHours(12);
        c.Exec("DELETE FROM staff_tokens WHERE expires_at < $n", ("$n", Db.Iso(DateTimeOffset.UtcNow)));
        c.Exec("INSERT INTO staff_tokens(token_hash,staff_id,expires_at) VALUES($h,$s,$e)", ("$h", Sha(token)), ("$s", u.id), ("$e", Db.Iso(exp)));
        audit.Write(u.id, null, "auth.login");
        return new { token, id = u.id, username = u.user, role = u.role, displayName = u.name, expiresAt = exp };
    }

    /// <summary>Asks a signed-in person for their password again before something dangerous. Five wrong answers lock it for 5 minutes.</summary>
    public bool ConfirmPassword(long staffId, string? password)
    {
        var key = $"confirm:{staffId}";
        lock (_l)
            if (_fails.TryGetValue(key, out var f) && f.fails >= 5 && f.until > DateTimeOffset.UtcNow)
                throw new ApiException(429, "Too many wrong passwords. Wait 5 minutes.");
        using var c = db.Open();
        var hash = c.Scalar<string>("SELECT password_hash FROM staff WHERE id=$i AND active=1", ("$i", staffId));
        var ok = hash is not null && !string.IsNullOrEmpty(password) && VerifySecret(password, hash);
        lock (_l)
        {
            if (ok) _fails.Remove(key);
            else { _fails.TryGetValue(key, out var f); _fails[key] = (f.fails + 1, DateTimeOffset.UtcNow.AddMinutes(5)); }
        }
        if (!ok) audit.Write(staffId, null, "auth.confirm_failed");
        return ok;
    }

    public void RevokeCurrent(HttpRequest req)
    {
        var h = req.Headers.Authorization.ToString();
        if (!h.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return;
        using var c = db.Open();
        c.Exec("DELETE FROM staff_tokens WHERE token_hash=$h", ("$h", Sha(h[7..].Trim())));
    }

    public void RevokeTokens(long staffId)
    {
        using var c = db.Open();
        c.Exec("DELETE FROM staff_tokens WHERE staff_id=$s", ("$s", staffId));
    }

    public StaffUser? FromRequest(HttpRequest req)
    {
        var h = req.Headers.Authorization.ToString();
        return h.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? FromToken(h[7..]) : null;
    }

    public StaffUser? FromToken(string? token)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 100) return null;
        using var c = db.Open();
        return c.Query(
            @"SELECT s.id,s.username,s.display_name,s.role FROM staff_tokens t JOIN staff s ON s.id=t.staff_id
              WHERE t.token_hash=$h AND t.expires_at > $n AND s.active=1",
            x => new StaffUser(x.GetInt64(0), x.GetString(1), x.GetString(2), x.GetString(3)),
            ("$h", Sha(token.Trim())), ("$n", Db.Iso(DateTimeOffset.UtcNow))).FirstOrDefault();
    }

    /// <summary>First run only: creates the owner account with a random password written to a local file.</summary>
    public static void EnsureOwner(Db db, string dataDir, ILogger log)
    {
        using var c = db.Open();
        if (c.Scalar<long>("SELECT COUNT(*) FROM staff") > 0) return;
        const string alphabet = "abcdefghjkmnpqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        var pw = new string(Enumerable.Range(0, 16).Select(_ => alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)]).ToArray());
        c.Exec("INSERT INTO staff(username,display_name,role,password_hash,created_at) VALUES('owner','Owner','owner',$h,$t)",
            ("$h", Hash(pw)), ("$t", Db.Iso(DateTimeOffset.UtcNow)));
        var file = Path.Combine(dataDir, "first-run-owner.txt");
        File.WriteAllText(file, $"username: owner\npassword: {pw}\nChange this password after first login, then delete this file.\n");
        log.LogWarning("First run: owner account created. Credentials written to {File}", file);
    }
}
