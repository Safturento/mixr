using System.Collections.Immutable;

namespace Mixr.Core.Routing;

public static class Planner
{
    public static Plan Build(Config config, World world)
    {
        var gates = config.Routes.ToDictionary(r => r.Id, r => ReadGate(config, world, r));
        var connections = config.Routes.SelectMany(r => Expand(world, r, gates[r.Id].Gate)).ToList();

        var quietReady = IsQuietReady(config, world, connections);
        if (!quietReady)
        {
            var trial = connections.ToList();
            Claim(world, trial, []);
            var needQuiet = Taken(trial).Where(app => FindDirect(trial, app) is null).ToHashSet();
            Claim(world, connections, needQuiet);
        }
        else
        {
            Claim(world, connections, []);
        }

        var taken = Taken(connections);
        LeaveOwnSoundAlone(world, connections, taken);
        SetTiming(world, connections, taken);
        connections.AddRange(OwnSound(world, taken));
        MarkSounding(world, connections);

        var reports = config.Routes.ToImmutableDictionary(
            r => r.Id,
            r => Report(world, r, gates[r.Id].Gate, gates[r.Id].Tests, connections));
        return new Plan(reports, [.. connections], Homes(config, world, connections, taken), quietReady);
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

    /// <param name="needQuiet">Apps that would have to go to the quiet device while it is not ready.</param>
    private static void Claim(World world, List<Connection> connections, HashSet<string> needQuiet)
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

            if (Obstacle(world, connection, needQuiet) is { } obstacle)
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

    private static ConnectionStatus? Obstacle(World world, Connection connection, HashSet<string> needQuiet)
    {
        if (connection.Source.Kind != SourceKind.App)
        {
            return null;
        }

        return world.App(connection.Source.Id!)?.Refusal switch
        {
            Refusal.Capture => ConnectionStatus.Refused,
            Refusal.Move when connection.Only => ConnectionStatus.Refused,
            _ => connection.Only && needQuiet.Contains(connection.Source.Id!) ? ConnectionStatus.NoQuiet : null,
        };
    }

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

    /// <summary>Apps that leave the output Windows would give them, because a route has a working one for them.</summary>
    private static HashSet<string> Taken(List<Connection> connections) =>
        [.. connections.Where(c => c.Only && Winner(connections, c).Status == ConnectionStatus.Ok).Select(c => c.Source.Id!)];

    /// <summary>
    /// The output where Windows can play a taken app itself, so nothing is late and no quiet device is needed. That takes
    /// full level and no delay, and every other output must be late enough for its copy to be ready.
    /// </summary>
    private static int? FindDirect(List<Connection> connections, string app)
    {
        var mine = Enumerable.Range(0, connections.Count)
            .Where(i => connections[i] is { Status: ConnectionStatus.Ok, Source.Kind: SourceKind.App } c && c.Source.Id == app)
            .ToList();
        var direct = mine.Where(i => connections[i] is { Delay: 0, Level: 100 }).ToList();
        return direct.Count == 1 && mine.All(i => i == direct[0] || connections[i].Delay >= Timing.App) ? direct[0] : null;
    }

    /// <summary>
    /// Makes every delay exact where the copies can be ready in time. Otherwise all outputs of the source move back by the
    /// same amount, so they still match each other. That is impossible when the original is heard too.
    /// </summary>
    private static void SetTiming(World world, List<Connection> connections, HashSet<string> taken)
    {
        var sources = Enumerable.Range(0, connections.Count)
            .Where(i => connections[i].Status == ConnectionStatus.Ok)
            .GroupBy(i => connections[i].Source)
            .ToList();
        foreach (var source in sources)
        {
            var earliest = Timing.Earliest(source.Key.Kind);
            var isTaken = source.Key.Kind == SourceKind.App && taken.Contains(source.Key.Id!);
            var direct = isTaken ? FindDirect(connections, source.Key.Id!) : null;
            var originalIsHeard = source.Key.Kind switch
            {
                SourceKind.App => !isTaken || direct is not null,
                SourceKind.Playback => world.Output(source.Key.Id) is { Virtual: false },
                _ => false,
            };
            var shift = originalIsHeard ? 0 : Math.Max(0, earliest - source.Min(i => connections[i].Delay));
            foreach (var i in source)
            {
                var c = connections[i];
                connections[i] = i == direct ? c with { Direct = true } : c with { Late = Math.Max(earliest, c.Delay + shift) };
            }
        }
    }

    private static ImmutableSortedDictionary<string, string> Homes(Config config, World world, List<Connection> connections, HashSet<string> taken)
    {
        var homes = ImmutableSortedDictionary.CreateBuilder<string, string>(StringComparer.Ordinal);
        foreach (var app in world.Apps.Where(a => taken.Contains(a.Id)))
        {
            homes[app.Id] = connections.FirstOrDefault(c => c.Direct && c.Source.Id == app.Id)?.Device ?? config.QuietDevice!;
        }

        return homes.ToImmutable();
    }

    private static Connection Winner(List<Connection> connections, Connection connection) =>
        connection.CoveredBy is { } winner ? connections[winner] : connection;

    private static void LeaveOwnSoundAlone(World world, List<Connection> connections, HashSet<string> taken)
    {
        for (var i = 0; i < connections.Count; i++)
        {
            var c = connections[i];
            if (c is { Status: ConnectionStatus.Ok, Source.Kind: SourceKind.App }
                && !taken.Contains(c.Source.Id!)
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

    private static IEnumerable<Connection> OwnSound(World world, HashSet<string> taken) =>
        from app in world.Apps
        where !taken.Contains(app.Id)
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

    private sealed class Feeds
    {
        private readonly Dictionary<string, HashSet<string>> _next = [];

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

        private bool Reaches(string from, string to) =>
            from == to || (_next.TryGetValue(from, out var targets) && targets.Any(t => Reaches(t, to)));
    }
}
