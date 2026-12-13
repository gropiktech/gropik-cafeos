using System.Runtime.InteropServices;

namespace Gropik.Agent;

/// <summary>
/// Notices when Windows slept or hibernated. Wall-clock time keeps running during sleep, but "unbiased interrupt time" does not,
/// so the difference between the two is the time spent asleep. The server credits that time back to the customer.
/// </summary>
public sealed class SleepWatch(ILogger<SleepWatch> log) : BackgroundService
{
    [DllImport("kernel32.dll")] static extern bool QueryUnbiasedInterruptTime(out ulong time100ns);

    long _pending;
    public int PendingSeconds => (int)Interlocked.Read(ref _pending);
    public int TakeSeconds() => (int)Interlocked.Exchange(ref _pending, 0);
    public void Add(int seconds) => Interlocked.Add(ref _pending, seconds);

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (!QueryUnbiasedInterruptTime(out var lastUnbiased)) return;
        var lastWall = DateTime.UtcNow;
        while (!ct.IsCancellationRequested)
        {
            try { await Task.Delay(1000, ct); } catch (OperationCanceledException) { break; }
            if (!QueryUnbiasedInterruptTime(out var unbiased)) continue;
            var wall = DateTime.UtcNow;
            var slept = (wall - lastWall).TotalSeconds - (unbiased - lastUnbiased) / 1e7;
            if (slept > 5) { Add((int)slept); log.LogInformation("The PC was asleep for about {S} seconds.", (int)slept); }
            lastWall = wall; lastUnbiased = unbiased;
        }
    }
}
