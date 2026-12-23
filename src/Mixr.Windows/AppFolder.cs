namespace Mixr.Windows;

public static class AppFolder
{
    /// <summary>
    /// Holds the journal of moved apps, the engine lock and the log. Windows keeps one output per app for the
    /// whole user, so there is one journal per user too, whichever config is in use.
    /// </summary>
    public static string Path { get; } =
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "mixr");
}
