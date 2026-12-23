using System.Diagnostics.CodeAnalysis;
using Mixr.Windows;

namespace Mixr.App;

internal static class Program
{
    private static readonly TimeSpan LockPatience = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan LockRetry = TimeSpan.FromMilliseconds(100);

    /// <summary>Arguments: <c>--tray</c> starts without a window, <c>--data FOLDER</c> keeps config somewhere else.</summary>
    [STAThread]
    private static void Main(string[] args)
    {
        if (Guard.TryRun(args))
        {
            return;
        }

        var folder = args.SkipWhile(a => a != "--data").ElementAtOrDefault(1)
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "mixr");
        using var showRequested = new EventWaitHandle(false, EventResetMode.AutoReset, EngineLock.NameFor(folder, "show"), out var first);
        if (!first)
        {
            showRequested.Set();
            return;
        }

        Log.Open(folder);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Write($"crashed: {e.ExceptionObject}");
        ApplicationConfiguration.Initialize();
        Application.SetColorMode(SystemColorMode.System);
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);

        if (!TryTakeLock(folder, out var engineLock))
        {
            MessageBox.Show("Another copy of mixr is still closing. Try again in a moment.", "mixr", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        using (engineLock)
        {
            Guard.Start(folder);
            using var app = new TrayApp(folder, engineLock, showRequested);
            if (!args.Contains("--tray"))
            {
                app.ShowWindow();
            }

            Application.Run(app);
        }
    }

    /// <summary>The guard of an earlier run can hold the lock for a moment while it looks for apps to put back.</summary>
    private static bool TryTakeLock(string folder, [NotNullWhen(true)] out EngineLock? engineLock)
    {
        var giveUpAt = DateTime.UtcNow + LockPatience;
        while ((engineLock = EngineLock.TryTake(folder)) is null && DateTime.UtcNow < giveUpAt)
        {
            Thread.Sleep(LockRetry);
        }

        return engineLock is not null;
    }
}
