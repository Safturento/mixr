using Mixr.Windows;

namespace Mixr.App;

internal static class Program
{
    private static readonly TimeSpan LockPatience = TimeSpan.FromSeconds(5);

    /// <summary>Arguments: <c>--tray</c> starts without a window, <c>--data FOLDER</c> keeps config somewhere else.</summary>
    [STAThread]
    private static void Main(string[] args)
    {
        using var quitRequested = QuitEvent.Open();
        if (quitRequested.WaitOne(0) || Guard.TryRun(args, quitRequested))
        {
            return;
        }

        using var showRequested = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\mixr-show", out var first);
        if (!first)
        {
            showRequested.Set();
            return;
        }

        Log.Open();
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Write($"crashed: {e.ExceptionObject}");
        ApplicationConfiguration.Initialize();
        Application.SetColorMode(SystemColorMode.System);
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);

        var tray = args.Contains("--tray");
        using var updater = new Updater(typeof(Program).Assembly.GetName().Version!, AppFolder.Path, Updater.FeedFromEnvironment());
        if (updater.TryInstallReady(windowOpen: !tray, quitRequested))
        {
            return;
        }

        using var engineLock = EngineLock.TryTake(LockPatience);
        if (engineLock is null)
        {
            MessageBox.Show("Another copy of mixr is still closing. Try again in a moment.", "mixr", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        Guard.Start();
        using var app = new TrayApp(args.SkipWhile(a => a != "--data").ElementAtOrDefault(1) ?? AppFolder.Path, engineLock, updater, showRequested, quitRequested);
        if (!tray)
        {
            app.ShowWindow();
        }

        Application.Run(app);
    }
}
