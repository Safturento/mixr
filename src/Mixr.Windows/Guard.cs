using System.Diagnostics;
using System.Globalization;

namespace Mixr.Windows;

/// <summary>
/// A second small process that outlives a crash. It waits for the engine to end and puts every parked
/// app back. An app that is closed can only be put back when it runs again, so the guard stays until then.
/// </summary>
public static class Guard
{
    internal const string Argument = "--guard";
    private static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(1);

    public static void Start()
    {
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true };
        start.ArgumentList.Add(Argument);
        start.ArgumentList.Add(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
        Process.Start(start)?.Dispose();
    }

    /// <summary>
    /// Runs as the guard when the command line asks for it. Without a process id there is no engine to wait for.
    /// When setup asks mixr to quit, the guard finishes its current try and leaves. The journal stays for the next start.
    /// </summary>
    /// <returns>False when this is a normal start.</returns>
    public static bool TryRun(string[] args, WaitHandle quit)
    {
        if (args is not [Argument, .. var engine])
        {
            return false;
        }

        Log.Open();
        if (engine is [var id])
        {
            WaitForExit(int.Parse(id, CultureInfo.InvariantCulture));
        }

        while (EngineLock.TryTake() is { } taken)
        {
            using (taken)
            {
                if (new Parking().ReleaseAll())
                {
                    return true;
                }
            }

            if (quit.WaitOne(RetryInterval))
            {
                return true;
            }
        }

        return true;
    }

    private static void WaitForExit(int id)
    {
        try
        {
            using var engine = Process.GetProcessById(id);
            engine.WaitForExit();
        }
        catch (ArgumentException)
        {
            // The engine ended before the guard could look at it.
        }
    }
}
