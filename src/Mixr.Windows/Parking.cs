using System.Collections.Immutable;

namespace Mixr.Windows;

/// <param name="Path">The program file. Windows keeps the output per file, and two copies of an app can share a name.</param>
/// <param name="Prior">The output each role had before mixr moved the app. Null follows the Windows default.</param>
internal sealed record ParkedApp(string App, string Path, string QuietEndpointId, ImmutableArray<string?> Prior);

/// <summary>
/// Moves apps to the quiet device and back. Windows keeps the move after mixr is gone, so every move is
/// written to a file first. Whoever finds an entry there, this process or the guard, can undo it.
/// </summary>
internal sealed class Parking
{
    private readonly JsonFile<ImmutableArray<ParkedApp>> _file = new(Path.Combine(AppFolder.Path, "parked.json"), []);
    private ImmutableArray<ParkedApp> _entries;

    public Parking() => _entries = _file.Read();

    /// <summary>Apps that are on the quiet device because of mixr, including closed ones Windows would put back there.</summary>
    public IEnumerable<string> Apps => _entries.Select(e => e.App).Distinct();

    /// <summary>Whether all of the app's sound goes to the quiet device now, checked with Windows.</summary>
    /// <param name="processes">The app's processes that have opened audio.</param>
    public bool IsParked(string app, IReadOnlyList<uint> processes) =>
        processes.Select(p => (Entry: Find(app, FileOf(p, app)), Roles: AppOutputPolicy.Read(p))).Where(p => p.Roles is not null).ToList() is { Count: > 0 } readable
        && readable.All(p => p.Roles!.All(role => role == p.Entry?.QuietEndpointId));

    /// <summary>The output the app has when mixr leaves it alone. Null follows the Windows default.</summary>
    public string? OwnOutput(string app, IEnumerable<uint> processes)
    {
        const int multimedia = 1;
        return _entries.FirstOrDefault(e => e.App == app) is { } entry
            ? entry.Prior[multimedia]
            : processes.Select(AppOutputPolicy.Read).FirstOrDefault(roles => roles is not null)?[multimedia];
    }

    /// <summary>Moves the app to the quiet device. Safe to repeat.</summary>
    /// <param name="processes">The app's processes that have opened audio. Windows refuses to move any other.</param>
    /// <returns>False when Windows refuses. Part of the app can then be on the quiet device, so release it.</returns>
    public bool Park(string app, IReadOnlyList<uint> processes, string quietEndpointId) =>
        processes.GroupBy(p => FileOf(p, app)).All(copy => ParkCopy(app, copy.Key, [.. copy], quietEndpointId));

    /// <summary>Puts the app back where it was. Safe to repeat.</summary>
    /// <returns>False when a copy of the app is closed. Its entry then stays until it runs again.</returns>
    public bool Release(string app, IReadOnlyList<uint> processes)
    {
        var running = processes.ToLookup(p => FileOf(p, app));
        foreach (var entry in _entries.Where(e => e.App == app).ToList())
        {
            // An update can move a program to another folder. Nothing will start from the old file again.
            var replaced = running.Count > 0 && !running.Contains(entry.Path) && !File.Exists(entry.Path) && Directory.Exists(Path.GetPathRoot(entry.Path));
            if (replaced || running[entry.Path].Any(process => Restore(process, entry)))
            {
                Save(_entries.Remove(entry));
                Log.Write($"put {entry.Path} back");
            }
        }

        return !Apps.Contains(app);
    }

    /// <summary>Puts back every app that is running.</summary>
    /// <returns>True when nothing is left to put back.</returns>
    public bool ReleaseAll()
    {
        if (_entries.IsEmpty)
        {
            return true;
        }

        var processes = Processes.Snapshot();
        foreach (var app in Apps.ToList())
        {
            Release(app, [.. processes.Running(app)]);
        }

        return _entries.IsEmpty;
    }

    private static string FileOf(uint process, string app) => Processes.PathOf(process) ?? app;

    private static bool Restore(uint process, ParkedApp entry)
    {
        if (AppOutputPolicy.Read(process) is not { } current)
        {
            return false;
        }

        // A role the user changed meanwhile stays as it is. When the old output is gone for good, the default is better than silence.
        var restored = true;
        for (var role = 0; role < AppOutputPolicy.RoleCount; role++)
        {
            restored &= current[role] != entry.QuietEndpointId
                || AppOutputPolicy.Write(process, role, entry.Prior[role])
                || AppOutputPolicy.Write(process, role, null);
        }

        return restored;
    }

    private bool ParkCopy(string app, string path, IReadOnlyList<uint> processes, string quietEndpointId)
    {
        if (Find(app, path) is { } old && old.QuietEndpointId != quietEndpointId)
        {
            Release(app, processes);
            if (Find(app, path) is not null)
            {
                return false;
            }
        }

        foreach (var process in processes)
        {
            if (AppOutputPolicy.Read(process) is not { } current)
            {
                continue;
            }

            var entry = Find(app, path);
            if (entry is not null && current.All(role => role == quietEndpointId))
            {
                return true;
            }

            // Another value than our own is the user's latest choice, so that is what a restore must bring back.
            ImmutableArray<string?> prior = [.. current.Select((role, i) => entry is not null && role == quietEndpointId ? entry.Prior[i] : role)];
            Save([.. _entries.Where(e => e != entry), new ParkedApp(app, path, quietEndpointId, prior)]);
            if (AppOutputPolicy.WriteAll(process, quietEndpointId))
            {
                Log.Write($"parked {path}");
                return true;
            }
        }

        return false;
    }

    private ParkedApp? Find(string app, string path) => _entries.FirstOrDefault(e => e.App == app && e.Path == path);

    private void Save(ImmutableArray<ParkedApp> entries)
    {
        if (!entries.IsEmpty)
        {
            Autostart.SetRecovery(true);
        }

        _file.Write(entries);
        _entries = entries;
        if (entries.IsEmpty)
        {
            Autostart.SetRecovery(false);
        }
    }
}
