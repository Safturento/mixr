using Mixr.Core.Dsp;
using Mixr.Core.Routing;
using Mixr.Windows.Streams;

namespace Mixr.Windows;

internal sealed class Graph(Action streamFailed) : IDisposable
{
    private static readonly TimeSpan FadeOut = TimeSpan.FromMilliseconds(60);

    private readonly Dictionary<Tap, CaptureStream> _taps = [];
    private readonly Dictionary<string, RenderStream> _outputs = [];
    private readonly Dictionary<(Tap Tap, string Output), RunningLane> _lanes = [];

    public bool Apply(Plan plan, World world, Action<string, int> deviceRefused, Action<string> appRefused)
    {
        var wanted = Wanted(plan, world);
        CloseUnused(wanted.Keys);

        var complete = true;
        foreach (var (key, connection) in wanted)
        {
            if (TryOpen(_outputs, key.Output, () => new RenderStream(key.Output)) is { } outputError)
            {
                deviceRefused(key.Output, outputError);
                complete = false;
                continue;
            }

            if (TryOpen(_taps, key.Tap, key.Tap.Create) is { } tapError)
            {
                if (key.Tap.EndpointId is { } id)
                {
                    deviceRefused(id, tapError);
                    complete = false;
                }
                else if (Processes.PathOf(key.Tap.Process) is not null)
                {
                    appRefused(connection.Source.Id!);
                    complete = false;
                }

                continue;
            }

            if (_lanes.TryGetValue(key, out var lane))
            {
                lane.Connection = connection;
                lane.Lane.SetDelay(LaneDelay(connection));
            }
            else
            {
                _lanes[key] = new RunningLane(new Lane(LaneDelay(connection), 0), connection);
            }
        }

        Connect();
        return complete;
    }

    public bool Carries(string app) => _lanes.Values.Any(l => l.Connection.Source is { Kind: SourceKind.App } source && source.Id == app);

    /// <summary>Milliseconds from capture to hearing, by the clock of the output.</summary>
    public double LatencyTo(string endpointId) => _lanes.Single(l => l.Key.Output == endpointId).Value.Lane.LatencyMs;

    /// <summary>Whether every copy of the app has sound ready to play.</summary>
    public bool IsReady(string app) => _lanes.Values.Where(l => l.Connection.Source is { Kind: SourceKind.App } source && source.Id == app).All(l => l.Lane.IsFlowing);

    public int TimesEmpty => _lanes.Values.Sum(l => l.Lane.TimesEmpty);

    /// <summary>Lets lanes be heard. A moved app stays silent here until it has left its own output, so it never plays twice.</summary>
    public void SetLevels(Predicate<string> hasMoved)
    {
        foreach (var lane in _lanes.Values)
        {
            var c = lane.Connection;
            lane.Lane.Gain = c.Only && !hasMoved(c.Source.Id!) ? 0 : PerceptualGain(c.Level);
        }
    }

    public void RemoveFailed(Action<string, int> refused)
    {
        foreach (var (id, stream) in _outputs.Where(o => o.Value.Error is not null).ToList())
        {
            refused(id, stream.Error!.Value);
            Remove(_outputs, id);
        }

        foreach (var (tap, stream) in _taps.Where(t => t.Value.Error is not null).ToList())
        {
            if (tap.EndpointId is { } id)
            {
                refused(id, stream.Error!.Value);
            }

            Remove(_taps, tap);
        }

        foreach (var key in _lanes.Keys.Where(k => !_outputs.ContainsKey(k.Output) || !_taps.ContainsKey(k.Tap)).ToList())
        {
            _lanes.Remove(key);
        }
    }

    public void Dispose()
    {
        CloseUnused([]);
    }

    /// <summary>A lane with no delay is heard as early as this kind of source allows.</summary>
    private static int LaneDelay(Connection connection) => connection.Late - Timing.Earliest(connection.Source.Kind);

    private static float PerceptualGain(int level) => level / 100f * (level / 100f);

    private static Dictionary<(Tap Tap, string Output), Connection> Wanted(Plan plan, World world)
    {
        var wanted = new Dictionary<(Tap, string), Connection>();
        foreach (var connection in plan.Connections.Where(c => c.Runs))
        {
            var output = world.Output(connection.Device)!.EndpointId;
            foreach (var tap in Tap.For(connection.Source, world))
            {
                wanted[(tap, output)] = connection;
            }
        }

        return wanted;
    }

    private static void Remove<TKey, TStream>(Dictionary<TKey, TStream> streams, TKey key)
        where TKey : notnull
        where TStream : AudioThread
    {
        streams[key].Dispose();
        streams.Remove(key);
    }

    private int? TryOpen<TKey, TStream>(Dictionary<TKey, TStream> streams, TKey key, Func<TStream> create)
        where TKey : notnull
        where TStream : AudioThread
    {
        if (streams.ContainsKey(key))
        {
            return null;
        }

        var stream = create();
        stream.Failed += streamFailed;
        if (stream.Open())
        {
            streams[key] = stream;
            return null;
        }

        Log.Write($"{key} would not open: 0x{stream.Error:X8}");
        stream.Dispose();
        return stream.Error;
    }

    private void CloseUnused(IReadOnlyCollection<(Tap Tap, string Output)> wanted)
    {
        var unused = _lanes.Keys.Except(wanted).ToList();
        if (unused.Any(key => _lanes[key].Lane.Gain > 0))
        {
            unused.ForEach(key => _lanes[key].Lane.Gain = 0);
            Thread.Sleep(FadeOut);
        }

        if (unused.Count > 0)
        {
            unused.ForEach(key => _lanes.Remove(key));
            Connect();
        }

        foreach (var id in _outputs.Keys.Except(wanted.Select(w => w.Output)).ToList())
        {
            Remove(_outputs, id);
        }

        foreach (var tap in _taps.Keys.Except(wanted.Select(w => w.Tap)).ToList())
        {
            Remove(_taps, tap);
        }
    }

    private void Connect()
    {
        foreach (var (tap, stream) in _taps)
        {
            stream.Lanes = [.. _lanes.Where(l => l.Key.Tap == tap).Select(l => l.Value.Lane)];
        }

        foreach (var (id, stream) in _outputs)
        {
            stream.Lanes = [.. _lanes.Where(l => l.Key.Output == id).Select(l => l.Value.Lane)];
        }
    }

    private sealed class RunningLane(Lane lane, Connection connection)
    {
        public Lane Lane { get; } = lane;

        public Connection Connection { get; set; } = connection;
    }
}

internal sealed record Tap(SourceKind Kind, uint Process, string? EndpointId)
{
    public static IEnumerable<Tap> For(ResolvedSource source, World world) => source.Kind switch
    {
        SourceKind.App => world.App(source.Id!)!.Roots.Select(root => new Tap(SourceKind.App, root, null)),
        SourceKind.Input => [new Tap(SourceKind.Input, 0, world.Input(source.Id)!.EndpointId)],
        _ => [new Tap(SourceKind.Playback, 0, world.Output(source.Id)!.EndpointId)],
    };

    public CaptureStream Create() => Kind switch
    {
        SourceKind.App => CaptureStream.App(Process),
        SourceKind.Input => CaptureStream.Microphone(EndpointId!),
        _ => CaptureStream.OutputLoopback(EndpointId!),
    };
}
