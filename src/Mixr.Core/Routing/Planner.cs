using System.Collections.Immutable;

namespace Mixr.Core.Routing;

/// <summary>Decides all routing. The same config and world always give the same plan.</summary>
public static class Planner
{
    public static Plan Build(Config config, World world)
    {
        var gates = config.Routes.ToDictionary(r => r.Id, r => ReadGate(config, world, r));
        var connections = config.Routes.SelectMany(r => Expand(world, r, gates[r.Id].Gate)).ToList();

        var quietReady = IsQuietReady(config, world, connections);
        Claim(world, connections, quietReady);
        var parked = ChooseParked(connections);
        LeaveOwnSoundAlone(world, connections, parked);
        connections.AddRange(OwnSound(world, parked));
        MarkSounding(world, connections);

        var reports = config.Routes.ToImmutableDictionary(
            r => r.Id,
            r => Report(world, r, gates[r.Id].Gate, gates[r.Id].Tests, connections));
        return new Plan(reports, [.. connections], [.. parked.Order(StringComparer.Ordinal)], quietReady);
    }

    public static string? ResolveOutput(World world, string device) =>
        device == DeviceKeys.Default ? world.DefaultOut : device;

    public static ResolvedSource Resolve(World world, SourceRef source) => source.Kind switch
    {
        SourceKind.App => new(SourceKind.App, source.Id),
        SourceKind.Input => new(SourceKind.Input, source.Id == DeviceKeys.Default ? world.DefaultIn : source.Id),
        SourceKind.Playback => new(SourceKind.Playback, ResolveOutput(world, source.Id)),
        _ => throw new ArgumentOutOfRangeException(nameof(source)),
    };

    private static (Gate Gate, ImmutableArray<bool> Tests) ReadGate(Config config, World world, Route route)
    {
        ImmutableArray<bool> tests = [.. route.Tests.Select(t => Holds(world, t))];
        var met = tests.IsEmpty || (route.Match == Match.Any ? tests.Any(t => t) : tests.All(t => t));
        var gate = !route.Enabled ? Gate.Off : config.Paused ? Gate.Paused : met ? Gate.Active : Gate.Waiting;
        return (gate, tests);
    }

    private static bool Holds(World world, Test test) => test.Kind switch
    {
        TestKind.Connected => (world.Device(test.Flow, test.Device)?.Connected ?? false) == test.Is,
        TestKind.Default => (world.DefaultOf(test.Flow) == test.Device) == test.Is,
        _ => throw new ArgumentOutOfRangeException(nameof(test)),
    };

    private static IEnumerable<Connection> Expand(World world, Route route, Gate gate) =>
        from source in route.Sources
        let resolved = Resolve(world, source)
        from output in route.Outputs
        select new Connection(
            route.Id,
            resolved,
            ResolveOutput(world, output.Device),
            output.Device,
            output.Level,
            output.Delay,
            route.Only && source.Kind == SourceKind.App,
            gate == Gate.Active ? ConnectionStatus.Ok : ConnectionStatus.Inactive,
            IsPresent(world, resolved));

    private static bool IsPresent(World world, ResolvedSource source) => source.Kind switch
    {
        SourceKind.App => world.App(source.Id!) is not null,
        SourceKind.Input => world.Input(source.Id) is { Connected: true, Held: false },
        _ => world.Output(source.Id) is { Connected: true, Held: false },
    };

    /// <summary>
    /// Gives each source and device pair to one connection. Higher routes go first. Inside a route a
    /// device picked by name goes before the Windows default, because its level and delay were set for it.
    /// </summary>
    private static void Claim(World world, List<Connection> connections, bool quietReady)
    {
        var claims = new Dictionary<(string Source, string Device), int>();
        var feeds = new Feeds();
        var order = connections.Select((c, i) => (c.Route, Follows: c.Asked == DeviceKeys.Default, Index: i))
            .GroupBy(x => x.Route)
            .SelectMany(route => route.OrderBy(x => x.Follows))
            .Select(x => x.Index);

        foreach (var index in order)
        {
            var connection = connections[index];
            if (connection.Status != ConnectionStatus.Ok)
            {
                continue;
            }

            if (world.Output(connection.Device) is not { Connected: true } output)
            {
                connections[index] = connection with { Status = ConnectionStatus.Missing };
                continue;
            }

            if (Obstacle(world, connection, quietReady) is { } obstacle)
            {
                connections[index] = connection with { Status = obstacle };
                continue;
            }

            if (claims.TryGetValue((connection.Source.Key, output.Id), out var winner))
            {
                connections[index] = connection with { Status = ConnectionStatus.Covered, CoveredBy = winner };
                continue;
            }

            if (HeardDevice(world, connection.Source) is { } heard && !feeds.TryAdd(heard, output.Id))
            {
                connections[index] = connection with { Status = ConnectionStatus.Loop };
                continue;
            }

            claims[(connection.Source.Key, output.Id)] = index;
            if (output.Held)
            {
                connections[index] = connection with { Status = ConnectionStatus.Held };
            }
        }
    }

    /// <summary>Why mixr cannot take this app's sound at all. Such a connection claims no device, so a lower route can still use it.</summary>
    private static ConnectionStatus? Obstacle(World world, Connection connection, bool quietReady)
    {
        if (connection.Source.Kind != SourceKind.App)
        {
            return null;
        }

        return world.App(connection.Source.Id!)?.Refusal switch
        {
            Refusal.Capture => ConnectionStatus.Refused,
            Refusal.Move when connection.Only => ConnectionStatus.Refused,
            _ => connection.Only && !quietReady ? ConnectionStatus.NoQuiet : null,
        };
    }

    /// <summary>The output whose sound this source carries, if it carries one.</summary>
    private static string? HeardDevice(World world, ResolvedSource source) => source.Kind switch
    {
        SourceKind.Playback => source.Id,
        SourceKind.Input => world.Input(source.Id)?.CableFrom,
        _ => null,
    };

    private static bool IsQuietReady(Config config, World world, List<Connection> connections) =>
        world.QuietBlocker is null
        && world.Output(config.QuietDevice) is { Connected: true, Held: false } quiet
        && quiet.Id != world.DefaultOut
        && !connections.Any(c => c.Status != ConnectionStatus.Inactive && (c.Device == quiet.Id || HeardDevice(world, c.Source) == quiet.Id));

    /// <summary>An app leaves its own output only when mixr has somewhere working to play it.</summary>
    private static HashSet<string> ChooseParked(List<Connection> connections) =>
        [.. connections.Where(c => c.Only && c.Present && Winner(connections, c).Status == ConnectionStatus.Ok).Select(c => c.Source.Id!)];

    /// <summary>The connection that decides how this source plays on this device.</summary>
    private static Connection Winner(List<Connection> connections, Connection connection) =>
        connection.CoveredBy is { } winner ? connections[winner] : connection;

    private static void LeaveOwnSoundAlone(World world, List<Connection> connections, HashSet<string> parked)
    {
        for (var i = 0; i < connections.Count; i++)
        {
            var c = connections[i];
            if (c is { Status: ConnectionStatus.Ok, Source.Kind: SourceKind.App }
                && !parked.Contains(c.Source.Id!)
                && world.App(c.Source.Id!) is { } app
                && c.Device == OwnDevice(world, app)?.Id)
            {
                connections[i] = c with { Status = ConnectionStatus.Already };
            }
        }
    }

    /// <summary>Where Windows plays the app. An app whose own output is gone falls back to the default.</summary>
    private static Device? OwnDevice(World world, App app) =>
        world.Output(app.OwnOutput) is { Connected: true } own ? own : world.Output(world.DefaultOut);

    private static IEnumerable<Connection> OwnSound(World world, HashSet<string> parked) =>
        from app in world.Apps
        where !parked.Contains(app.Id)
        let output = OwnDevice(world, app)
        select new Connection(
            Connection.Windows,
            new ResolvedSource(SourceKind.App, app.Id),
            output?.Id,
            app.OwnOutput ?? DeviceKeys.Default,
            100,
            0,
            false,
            output switch
            {
                { Connected: true, Held: false } => ConnectionStatus.Ok,
                { Connected: true } => ConnectionStatus.Held,
                _ => ConnectionStatus.Missing,
            },
            true);

    private static void MarkSounding(World world, List<Connection> connections)
    {
        var ok = connections.Where(c => c.Status == ConnectionStatus.Ok && c.Present).ToList();
        var loud = new HashSet<string>();
        bool Sounds(Connection c) => c.Source.Kind switch
        {
            SourceKind.App => world.App(c.Source.Id!) is { Playing: true },
            _ => HeardDevice(world, c.Source) is not { } heard || loud.Contains(heard),
        };

        // Copies of a device can feed further copies. Feeds never form a cycle, so this settles.
        while (ok.Where(Sounds).Any(c => loud.Add(c.Device!)))
        {
        }

        for (var i = 0; i < connections.Count; i++)
        {
            var c = connections[i];
            connections[i] = c with { Sounding = c is { Status: ConnectionStatus.Ok, Present: true } && Sounds(c) };
        }
    }

    private static RouteReport Report(World world, Route route, Gate gate, ImmutableArray<bool> tests, List<Connection> all)
    {
        var mine = all.Where(c => c.Route == route.Id).ToList();
        var echo = FindEcho(mine, all);
        var state = gate switch
        {
            Gate.Off => RouteState.Off,
            Gate.Paused => RouteState.Paused,
            Gate.Waiting => RouteState.Waiting,
            _ when mine.Count == 0 => RouteState.Incomplete,
            _ => ActiveState(world, mine, all),
        };
        return new RouteReport(gate, state, tests, echo);
    }

    private static RouteState ActiveState(World world, List<Connection> mine, List<Connection> all)
    {
        var good = mine.Select(c => Winner(all, c)).Where(c => c.Status is ConnectionStatus.Ok or ConnectionStatus.Already).ToList();
        if (good.Count == 0)
        {
            return RouteState.Stuck;
        }

        if (!good.Any(c => c.Present))
        {
            return RouteState.Absent;
        }

        var sounding = good.Any(c =>
            c.Sounding || (c.Status == ConnectionStatus.Already && world.App(c.Source.Id!) is { Playing: true }));
        return sounding ? RouteState.Playing : RouteState.Silent;
    }

    private static ImmutableArray<Echo> FindEcho(List<Connection> mine, List<Connection> all)
    {
        var ok = all.Where(c => c.Status == ConnectionStatus.Ok).ToList();
        return
        [
            .. (from copy in mine
                where copy is { Status: ConnectionStatus.Ok, Source.Kind: SourceKind.Playback }
                from direct in ok
                where direct.Source.Kind == SourceKind.App && direct.Device == copy.Device
                where ok.Any(c => c.Source == direct.Source && c.Device == copy.Source.Id)
                select new Echo(direct.Source.Id!, copy.Device!)).Distinct(),
        ];
    }

    /// <summary>Which outputs are copied into which others.</summary>
    private sealed class Feeds
    {
        private readonly Dictionary<string, HashSet<string>> _next = [];

        /// <summary>Adds a copy unless it would let a device hear itself.</summary>
        public bool TryAdd(string from, string to)
        {
            if (Reaches(to, from))
            {
                return false;
            }

            if (!_next.TryGetValue(from, out var targets))
            {
                _next[from] = targets = [];
            }

            targets.Add(to);
            return true;
        }

        // Only called on a graph without cycles, so it always ends.
        private bool Reaches(string from, string to) =>
            from == to || (_next.TryGetValue(from, out var targets) && targets.Any(t => Reaches(t, to)));
    }
}
