using System.Collections.Immutable;

namespace Mixr.Core.Routing;

/// <summary>A change to the config, asked for by the UI or the tray menu.</summary>
public abstract record Edit : UiMessage
{
    /// <summary>Adds the route, or replaces the one with the same id.</summary>
    /// <param name="Gesture">Edits with the same gesture in quick succession, like a slider drag, undo together.</param>
    public sealed record PutRoute(Route Route, string? Gesture = null) : Edit;

    public sealed record DeleteRoute(string Id) : Edit;

    public sealed record MoveRoute(string Id, int By) : Edit;

    public sealed record SetPaused(bool Paused) : Edit;

    public sealed record RenameDevice(string Id, string Name) : Edit;

    public sealed record SetQuietDevice(string? Id) : Edit;

    public sealed record Undo : Edit;
}

/// <summary>Holds the current config and the steps back from it.</summary>
public sealed class ConfigEditor(Config initial, TimeProvider clock)
{
    private const int MaxSteps = 50;
    private const int MaxNameLength = 80;
    private static readonly TimeSpan GestureGap = TimeSpan.FromMilliseconds(900);

    private readonly List<Config> _history = [];
    private string? _gesture;
    private DateTimeOffset _gestureAt;

    public Config Config { get; private set; } = initial;

    public bool CanUndo => _history.Count > 0;

    /// <summary>Applies an edit. <paramref name="world"/> supplies the details of devices the config starts to mention.</summary>
    public void Apply(Edit edit, World world)
    {
        if (edit is Edit.Undo)
        {
            if (CanUndo)
            {
                Config = _history[^1];
                _history.RemoveAt(_history.Count - 1);
            }

            _gesture = null;
            return;
        }

        var next = Remember(Change(Config, edit), world);
        var now = clock.GetUtcNow();
        var gesture = edit is Edit.PutRoute { Gesture: { } name } put ? put.Route.Id + name : null;
        var continues = gesture is not null && gesture == _gesture && now - _gestureAt < GestureGap;
        if (!continues)
        {
            _history.Add(Config);
            if (_history.Count > MaxSteps)
            {
                _history.RemoveAt(0);
            }
        }

        _gesture = gesture;
        _gestureAt = now;
        Config = next;
    }

    /// <summary>Records that Windows gave known devices new ids. Not an edit, so it is not undone.</summary>
    public bool Rebind(ImmutableArray<KnownDevice> devices)
    {
        if (devices.SequenceEqual(Config.Devices))
        {
            return false;
        }

        Config = Config with { Devices = devices };
        return true;
    }

    /// <summary>On a fresh config, takes the only virtual output as the quiet device. With several, the user picks.</summary>
    public bool PickQuietDevice(World world)
    {
        if (Config is not { QuietDevice: null, Routes.IsEmpty: true } || CanUndo)
        {
            return false;
        }

        var candidates = world.Outputs.Where(o => o is { Virtual: true, Connected: true } && o.Id != world.DefaultOut).ToList();
        if (candidates.Count != 1)
        {
            return false;
        }

        Config = Remember(Config with { QuietDevice = candidates[0].Id }, world);
        return true;
    }

    private static Config Change(Config config, Edit edit)
    {
        switch (edit)
        {
            case Edit.PutRoute put:
                var route = Clean(put.Route);
                var at = IndexOf(config, route.Id);
                return config with { Routes = at < 0 ? config.Routes.Add(route) : config.Routes.SetItem(at, route) };

            case Edit.DeleteRoute delete:
                return config with { Routes = config.Routes.RemoveAll(r => r.Id == delete.Id) };

            case Edit.MoveRoute move:
                var from = IndexOf(config, move.Id);
                if (from < 0)
                {
                    return config;
                }

                var to = Math.Clamp(from + move.By, 0, config.Routes.Length - 1);
                return config with { Routes = config.Routes.RemoveAt(from).Insert(to, config.Routes[from]) };

            case Edit.SetPaused pause:
                return config with { Paused = pause.Paused };

            case Edit.RenameDevice rename:
                var name = Trim(rename.Name);
                return config with { Names = name is null ? config.Names.Remove(rename.Id) : config.Names.SetItem(rename.Id, name) };

            case Edit.SetQuietDevice quiet:
                return config with { QuietDevice = quiet.Id };

            default:
                throw new ArgumentOutOfRangeException(nameof(edit));
        }
    }

    private static int IndexOf(Config config, string routeId) =>
        config.Routes.IndexOf(config.Routes.FirstOrDefault(r => r.Id == routeId)!);

    /// <summary>Forces a route from outside into the ranges the engine relies on.</summary>
    private static Route Clean(Route route) => route with
    {
        Name = Trim(route.Name),
        Sources = [.. route.Sources.Select(s => s.Kind == SourceKind.App ? s with { Id = s.Id.ToLowerInvariant() } : s).Distinct()],
        Outputs =
        [
            .. route.Outputs.DistinctBy(o => o.Device).Select(o => o with
            {
                Level = Math.Clamp(o.Level, 0, 100),
                Delay = Math.Clamp(o.Delay, 0, Dsp.Lane.MaxDelayMs),
            }),
        ],
    };

    private static string? Trim(string? name)
    {
        var trimmed = name?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed[..Math.Min(trimmed.Length, MaxNameLength)];
    }

    /// <summary>Keeps <see cref="Config.Devices"/> complete, so a mentioned device can be found after a re-plug.</summary>
    private static Config Remember(Config config, World world)
    {
        var mentioned = config.Routes
            .SelectMany(r => r.Outputs.Select(o => (Flow.Output, o.Device))
                .Concat(r.Sources.Where(s => s.Kind != SourceKind.App).Select(s => (s.Kind == SourceKind.Input ? Flow.Input : Flow.Output, s.Id)))
                .Concat(r.Tests.Select(t => (t.Flow, t.Device))))
            .Append((Flow.Output, config.QuietDevice ?? DeviceKeys.Default));

        var known = config.Devices.Select(d => d.Key).ToHashSet();
        var added = new List<KnownDevice>();
        foreach (var (flow, key) in mentioned)
        {
            if (world.Device(flow, key) is { } device && known.Add(key))
            {
                added.Add(new KnownDevice(key, flow, device.EndpointId, DeviceNames.Plain(device.SysName)));
            }
        }

        return added.Count == 0 ? config : config with { Devices = config.Devices.AddRange(added) };
    }
}
