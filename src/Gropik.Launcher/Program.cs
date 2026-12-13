using System.Windows;

namespace Gropik.Launcher;

public static class Program
{
    /// <summary>--fail-open: do not lock when the agent is unreachable. For development on your own PC only.</summary>
    [STAThread]
    public static void Main(string[] args)
    {
        using var mutex = new Mutex(true, @"Local\GropikLauncher", out var first);
        if (!first) return;
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var host = new UiHost(args.Contains("--fail-open"));
        app.Startup += (_, _) => host.Start();
        app.Run();
    }
}
