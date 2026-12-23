using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Mixr.Windows;

/// <param name="Path">The program file. Windows keeps the output per file, and two copies of an app can share a name.</param>
/// <param name="Prior">The output each role had before mixr moved the app. Null follows the Windows default.</param>
/// <param name="Earlier">Where else mixr sent the app since its last complete move. Parts of it can still be there.</param>
internal sealed record ParkedApp(
    string App,
    string Path,
    [property: JsonPropertyName("quietEndpointId")] string EndpointId,
    ImmutableArray<string?> Prior,
    ImmutableArray<string> Earlier = default)
{
    /// <summary>Whether mixr chose this output. Any other one is the user's latest choice.</summary>
    public bool IsOurs(string? endpointId) => endpointId is not null && (endpointId == EndpointId || Traces.Contains(endpointId));

    /// <summary>What to remember when the next move starts.</summary>
    [JsonIgnore]
    public ImmutableArray<string> Traces => Earlier.IsDefault ? [] : Earlier;
}

/// <summary>
/// Moves apps to another output, often the quiet device, and back. Windows keeps the move after mixr is gone, so every move is
/// written to a file first. Whoever finds an entry there, this process or the guard, can undo it.
/// </summary>
internal sealed class Parking
{
    private readonly JsonFile<ImmutableArray<ParkedApp>> _file = new(Path.Combine(AppFolder.Path, "parked.json"), []);
    private ImmutableArray<ParkedApp> _entries;

    public Parking() => _entries = _file.Read();

    public IEnumerable<string> Apps => _entries.Select(e => e.App).Distinct();

    /// <summary>Whether all of the app's sound goes to this output, as far as Windows says for the processes it knows.</summary>
    public static bool IsAt(string endpointId, IReadOnlyList<uint> processes)
    {
        var known = processes.Select(AppOutputPolicy.Read).Where(roles => roles is not null).ToList();
        return known.Count > 0 && known.All(roles => roles!.All(role => role == endpointId));
    }

    public string? OwnOutput(string app, IEnumerable<uint> processes)
    {
        const int multimedia = 1;
        return _entries.FirstOrDefault(e => e.App == app) is { } entry
            ? entry.Prior[multimedia]
            : processes.Select(AppOutputPolicy.Read).FirstOrDefault(roles => roles is not null)?[multimedia];
    }

    /// <param name="processes">The app's processes that have opened audio. Windows refuses to move any other.</param>
    public bool Park(string app, IReadOnlyList<uint> processes, string endpointId) =>
        processes.GroupBy(p => FileOf(p, app)).All(copy => ParkCopy(app, copy.Key, [.. copy], endpointId));

    /// <summary>Puts back the copies of the app that are running. The entry of a closed copy stays until it runs again.</summary>
    public void Release(string app, IReadOnlyList<uint> processes)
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
    }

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

        // A role the user changed meanwhile stays as it is. When the old output is gone, the default is better than silence.
        var restored = true;
        for (var role = 0; role < AppOutputPolicy.RoleCount; role++)
        {
            restored &= !entry.IsOurs(current[role])
                || AppOutputPolicy.Write(process, role, entry.Prior[role])
                || AppOutputPolicy.Write(process, role, null);
        }

        return restored;
    }

    private bool ParkCopy(string app, string path, IReadOnlyList<uint> processes, string endpointId)
    {
        foreach (var process in processes)
        {
            if (AppOutputPolicy.Read(process) is not { } current)
            {
                continue;
            }

            var entry = Find(app, path);
            if (entry?.EndpointId == endpointId && current.All(role => role == endpointId))
            {
                return true;
            }

            // An output other than our own is the user's latest choice, so a restore must bring that back.
            ImmutableArray<string?> prior = [.. current.Select((role, i) => entry is not null && entry.IsOurs(role) ? entry.Prior[i] : role)];
            var moved = new ParkedApp(app, path, endpointId, prior, entry is null ? [] : [.. entry.Traces.Append(entry.EndpointId).Distinct()]);
            Save([.. _entries.Where(e => e != entry), moved]);
            if (AppOutputPolicy.WriteAll(process, endpointId))
            {
                Save([.. _entries.Where(e => e != moved), moved with { Earlier = [] }]);
                Log.Write($"moved {path} to {endpointId}");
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
