using Microsoft.Win32;

namespace Mixr.Windows;

internal static class Autostart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string App = "mixr";
    private const string Recovery = "mixr recovery";

    public static bool IsOn
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(App) is not null;
        }
    }

    public static void Set(bool on) => Set(App, on ? "--tray" : null);

    public static void SetRecovery(bool on) => Set(Recovery, on ? Guard.Argument : null);

    private static void Set(string name, string? arguments)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (arguments is null)
        {
            key.DeleteValue(name, throwOnMissingValue: false);
        }
        else
        {
            key.SetValue(name, $"\"{Environment.ProcessPath}\" {arguments}");
        }
    }
}
