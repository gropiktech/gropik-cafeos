using System.Reflection;
using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Gropik.Server;

public sealed class ApiException(int status, string message) : Exception(message) { public int Status { get; } = status; }

public sealed class Db(string path)
{
    public string DataDir => Path.GetDirectoryName(path)!;
    readonly string _cs = $"Data Source={path}";
    readonly object _txLock = new();

    public SqliteConnection Open()
    {
        var c = new SqliteConnection(_cs);
        c.Open();
        c.Exec("PRAGMA foreign_keys=ON; PRAGMA journal_mode=WAL; PRAGMA synchronous=FULL; PRAGMA busy_timeout=5000;");   // FULL: a power cut never loses a committed change
        return c;
    }

    /// <summary>Runs work inside BEGIN IMMEDIATE ... COMMIT; rolls back on any exception.</summary>
    public T Tx<T>(Func<SqliteConnection, T> work)
    {
        lock (_txLock)
        {
            using var c = Open();
            c.Exec("BEGIN IMMEDIATE");
            try { var r = work(c); c.Exec("COMMIT"); return r; }
            catch { c.Exec("ROLLBACK"); throw; }
        }
    }

    public void Migrate()
    {
        using var c = Open();
        c.Exec("CREATE TABLE IF NOT EXISTS schema_version(name TEXT PRIMARY KEY, applied_at TEXT NOT NULL)");
        var asm = Assembly.GetExecutingAssembly();
        foreach (var res in asm.GetManifestResourceNames().Where(n => n.EndsWith(".sql")).OrderBy(n => n, StringComparer.Ordinal))
        {
            var name = res.Split(".Migrations.")[^1];
            if (c.Scalar<long>("SELECT COUNT(*) FROM schema_version WHERE name=$n", ("$n", name)) > 0) continue;
            using var rd = new StreamReader(asm.GetManifestResourceStream(res)!);
            var sql = rd.ReadToEnd();
            c.Exec("BEGIN IMMEDIATE");
            try
            {
                c.Exec(sql);
                c.Exec("INSERT INTO schema_version(name,applied_at) VALUES($n,$t)", ("$n", name), ("$t", Iso(DateTimeOffset.UtcNow)));
                c.Exec("COMMIT");
            }
            catch { c.Exec("ROLLBACK"); throw; }
        }
    }

    public static string Iso(DateTimeOffset t) => t.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
    public static DateTimeOffset Parse(string s) => DateTimeOffset.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
}

public static class DbExt
{
    static SqliteCommand Cmd(SqliteConnection c, string sql, (string, object?)[] ps)
    {
        var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (n, v) in ps) cmd.Parameters.AddWithValue(n, v ?? DBNull.Value);
        return cmd;
    }
    public static int Exec(this SqliteConnection c, string sql, params (string, object?)[] ps)
    { using var cmd = Cmd(c, sql, ps); return cmd.ExecuteNonQuery(); }

    public static T? Scalar<T>(this SqliteConnection c, string sql, params (string, object?)[] ps)
    {
        using var cmd = Cmd(c, sql, ps);
        var o = cmd.ExecuteScalar();
        if (o is null || o is DBNull) return default;
        var t = Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T);
        return (T)Convert.ChangeType(o, t, CultureInfo.InvariantCulture);
    }

    public static List<T> Query<T>(this SqliteConnection c, string sql, Func<SqliteDataReader, T> map, params (string, object?)[] ps)
    {
        using var cmd = Cmd(c, sql, ps);
        using var r = cmd.ExecuteReader();
        var list = new List<T>();
        while (r.Read()) list.Add(map(r));
        return list;
    }
}
