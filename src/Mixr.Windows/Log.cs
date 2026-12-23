using System.Globalization;

namespace Mixr.Windows;

/// <summary>A plain text log in <see cref="AppFolder"/>. Starts over when it grows past a megabyte.</summary>
public static class Log
{
    private const long MaxBytes = 1_000_000;
    private static readonly Lock Gate = new();
    private static string? _path;

    public static void Open()
    {
        Directory.CreateDirectory(AppFolder.Path);
        _path = Path.Combine(AppFolder.Path, "mixr.log");
        if (new FileInfo(_path) is { Exists: true, Length: > MaxBytes })
        {
            File.Move(_path, _path + ".old", overwrite: true);
        }
    }

    public static void Write(string line)
    {
        if (_path is null)
        {
            return;
        }

        lock (Gate)
        {
            // The guard process shares this file, so a write can lose a race. A lost log line is acceptable.
            try
            {
                File.AppendAllText(_path, string.Create(CultureInfo.InvariantCulture, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {line}{Environment.NewLine}"));
            }
            catch (IOException)
            {
            }
        }
    }
}
