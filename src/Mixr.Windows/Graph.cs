using Mixr.Core.Dsp;
using Mixr.Core.Routing;
using Mixr.Windows.Streams;

namespace Mixr.Windows;

/// <summary>The running audio streams. <see cref="Apply"/> makes them match a plan and changes nothing when they already do.</summary>
internal sealed class Graph(Action streamFailed) : IDisposable
{
    /// <summary>A lane fades within one block, and the device then plays what it already holds.</summary>
    private static readonly TimeSpan FadeOut = TimeSpan.FromMilliseconds(60);

    private readonly Dictionary<Tap, CaptureStream> _taps = [];
    private readonly Dictionary<string, RenderStream> _outputs = [];
    private readonly Dictionary<(Tap Tap, string Output), RunningLane> _lanes = [];

    /// <summary>Opens, updates and closes streams to match the plan. New lanes stay silent until <see cref="SetLevels"/>.</summary>
    /// <param name="deviceRefused">Called with the endpoint id and error of each device that would not open.</param>
    /// <param name="appRefused">Called with each app that Windows would not let mixr capture.</param>
    /// <returns>False when something would not open, so the caller should plan again.</returns>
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
                lane.Lane.SetDelay(connection.Delay);
            }
            else
            {
                _lanes[key] = new RunningLane(new Lane(connection.Delay, 0), connection);
            }
        }

        Connect();
        return complete;
    }

    /// <summary>Whether mixr can play this app right now, so that taking it off its own output is safe.</summary>
    public bool Carries(string app) => _lanes.Values.Any(l => l.Connection.Source is { Kind: SourceKind.App } source && source.Id == app);

    /// <summary>Time from capture to hearing in milliseconds, by the clock of the output.</summary>
    public double LatencyTo(string endpointId) => _lanes.Single(l => l.Key.Output == endpointId).Value.Lane.LatencyMs;

    /// <summary>Lets lanes be heard. A replaced app stays silent here until it has left its own output, so it never plays twice.</summary>
    public void SetLevels(Predicate<string> isParked)
    {
        foreach (var lane in _lanes.Values)
        {
            var c = lane.Connection;
            lane.Lane.Gain = c.Only && !isParked(c.Source.Id!) ? 0 : GainOf(c.Level);
        }
    }

    /// <summary>Drops streams that ended by themselves and reports the devices behind them.</summary>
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

    /// <summary>Follows how loudness is heard: half way on the slider sounds about half as loud.</summary>
    private static float GainOf(int level) => level / 100f * (level / 100f);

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

    /// <returns>The error when the stream would not open.</returns>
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

/// <summary>One thing to capture: a process tree or a device.</summary>
/// <param name="EndpointId">Null for an app.</param>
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
