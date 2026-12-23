using System.Collections.Immutable;

namespace Mixr.Windows;

/// <param name="Prior">The output each role had before mixr moved the app. Null follows the Windows default.</param>
internal sealed record ParkedApp(string App, string QuietEndpointId, ImmutableArray<string?> Prior);

/// <summary>
/// Moves apps to the quiet device and back. Windows keeps the move after mixr is gone, so every move is
/// written to a file first. Whoever finds an entry there, this process or the guard, can undo it.
/// </summary>
internal sealed class Parking
{
    private readonly JsonFile<ImmutableArray<ParkedApp>> _file;
    private ImmutableArray<ParkedApp> _entries;

    public Parking(string folder)
    {
        _file = new(Path.Combine(folder, "parked.json"), []);
        _entries = _file.Read();
    }

    /// <summary>Apps that are on the quiet device because of mixr, including closed ones Windows would put back there.</summary>
    public IEnumerable<string> Apps => _entries.Select(e => e.App);

    /// <summary>Whether the app is on the quiet device now, checked with Windows.</summary>
    public bool IsParked(string app, IEnumerable<uint> processes) =>
        Find(app) is { } entry && processes.Any(p => IsOn(p, entry.QuietEndpointId));

    /// <summary>The output the app has when mixr leaves it alone. Null follows the Windows default.</summary>
    public string? OwnOutput(string app, IEnumerable<uint> processes)
    {
        const int multimedia = 1;
        if (Find(app) is { } entry)
        {
            return entry.Prior[multimedia];
        }

        return AppOutputPolicy.Supported
            ? processes.Select(AppOutputPolicy.Read).FirstOrDefault(roles => roles is not null)?[multimedia]
            : null;
    }

    /// <summary>Moves the app to the quiet device. Safe to repeat.</summary>
    /// <returns>False when Windows refuses, for example because the app has not opened audio yet.</returns>
    public bool Park(string app, IReadOnlyList<uint> processes, string quietEndpointId)
    {
        foreach (var process in processes)
        {
            if (AppOutputPolicy.Read(process) is not { } current)
            {
                continue;
            }

            var entry = Find(app);
            if (entry?.QuietEndpointId == quietEndpointId && current.All(role => role == quietEndpointId))
            {
                return true;
            }

            // Another value than our own is the user's latest choice, so that is what a restore must bring back.
            var prior = current.Select((role, i) => entry is not null && role == entry.QuietEndpointId ? entry.Prior[i] : role);
            Save([.. _entries.Where(e => e.App != app), new ParkedApp(app, quietEndpointId, [.. prior])]);
            if (AppOutputPolicy.Write(process, [quietEndpointId, quietEndpointId, quietEndpointId]))
            {
                Log.Write($"parked {app}");
                return true;
            }
        }

        return false;
    }

    /// <summary>Puts the app back where it was. Safe to repeat.</summary>
    /// <returns>False when the app is closed. The entry then stays until the app runs again.</returns>
    public bool Release(string app, IEnumerable<uint> processes)
    {
        if (Find(app) is not { } entry)
        {
            return true;
        }

        foreach (var process in processes)
        {
            if (AppOutputPolicy.Read(process) is not { } current)
            {
                continue;
            }

            var restored = current.Select((role, i) => role == entry.QuietEndpointId ? entry.Prior[i] : role).ToArray();
            if (AppOutputPolicy.Write(process, restored))
            {
                Save([.. _entries.Where(e => e.App != app)]);
                Log.Write($"put {app} back");
                return true;
            }
        }

        return false;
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
            Release(app, processes.Running(app));
        }

        return _entries.IsEmpty;
    }

    private static bool IsOn(uint process, string endpointId) =>
        AppOutputPolicy.Read(process) is { } roles && roles.All(role => role == endpointId);

    private ParkedApp? Find(string app) => _entries.FirstOrDefault(e => e.App == app);

    private void Save(ImmutableArray<ParkedApp> entries)
    {
        _file.Write(entries);
        _entries = entries;
    }
}
