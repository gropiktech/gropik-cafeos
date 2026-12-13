namespace Gropik.Server;

/// <summary>
/// Repeated power cuts are the usual way a database gets damaged. Every 24 hours (and 30 seconds after start) this checks the
/// database and keeps a consistent copy in the backups folder (14 newest kept).
/// </summary>
public sealed class BackupService(Db db, ILogger<BackupService> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(30), ct); } catch (OperationCanceledException) { return; }
        while (!ct.IsCancellationRequested)
        {
            try { RunOnce(); } catch (Exception ex) { log.LogError(ex, "Backup failed"); }
            try { await Task.Delay(TimeSpan.FromHours(24), ct); } catch (OperationCanceledException) { break; }
        }
    }

    void RunOnce()
    {
        using var c = db.Open();
        var check = c.Scalar<string>("PRAGMA quick_check");
        if (check != "ok") { log.LogCritical("The database failed its integrity check ({Result}). Restore the newest file from the backups folder.", check); return; }

        var dir = Path.Combine(db.DataDir, "backups");
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, $"server-{DateTime.UtcNow:yyyyMMdd-HHmm}.db");
        if (File.Exists(file)) return;
        c.Exec($"VACUUM INTO '{file.Replace("'", "''")}'");
        foreach (var old in Directory.GetFiles(dir, "server-*.db").OrderByDescending(f => f).Skip(14)) File.Delete(old);
        log.LogInformation("Database backup written: {File}", file);
    }
}
