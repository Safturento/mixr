using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Runtime;
using Mixr.Core;
using Mixr.Core.Routing;
using NAudio.CoreAudioApi;

namespace Mixr.Windows;

public sealed record EngineOptions(string ConfigFolder)
{
    /// <summary>Off only in tests, which use tones too quiet to hear.</summary>
    public bool RefuseAudibleQuietDevice { get; init; } = true;
}

/// <summary>
/// Keeps the audio matching the config. One thread owns all changing state: it waits for something to
/// happen, reads Windows, plans, and makes the streams and parked apps match the plan.
/// </summary>
public sealed class Engine : IDisposable
{
    private static readonly TimeSpan IdleStep = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan MeterStep = TimeSpan.FromMilliseconds(50);
    private static readonly TimeSpan DeviceSettle = TimeSpan.FromMilliseconds(150);
    private static readonly TimeSpan DeviceRecheck = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan SaveDelay = TimeSpan.FromMilliseconds(500);
    private const int MaxReplans = 4;

    private readonly EngineOptions _options;
    private readonly bool _firstRun;
    private readonly BlockingCollection<Action> _inbox = [];
    private readonly Thread _thread;
    private readonly JsonFile<Config> _file;
    private readonly ConfigEditor _editor;
    private readonly Parking _parking;
    private readonly Graph _graph;

    private WindowsReader _reader = null!;
    private World _world = new([], [], null, null, []);
    private Plan _plan = new(ImmutableDictionary<string, RouteReport>.Empty, [], [], false);
    private DateTime? _devicesChangedAt;
    private DateTime _devicesReadAt;
    private DateTime? _saveAt;
    private DateTime _lastStep;
    private string? _lastState;
    private int _seq;
    private bool _stepNow = true;
    private bool _stopping;
    private volatile bool _metersWanted;

    /// <param name="engineLock">Proof that no other process moves apps. Hold it for as long as the engine lives.</param>
    public Engine(EngineOptions options, EngineLock engineLock)
    {
        ArgumentNullException.ThrowIfNull(engineLock);
        _options = options;
        var path = Path.Combine(options.ConfigFolder, "config.json");
        _firstRun = !File.Exists(path);
        _file = new(path, Config.Empty);
        _editor = new(_file.Read(), TimeProvider.System);
        _parking = new();
        _graph = new(() => Post(() => _stepNow = true));
        _thread = new Thread(Run) { Name = "engine" };
        GCSettings.LatencyMode = GCLatencyMode.SustainedLowLatency;
    }

    /// <summary>Raised on the engine thread whenever something the UI shows has changed.</summary>
    public event Action<StateMessage>? StateChanged;

    /// <summary>Raised on the engine thread about 20 times a second while <see cref="WatchMeters"/> is on.</summary>
    public event Action<MetersMessage>? MetersRead;

    public void Start() => _thread.Start();

    public void WatchMeters(bool on)
    {
        _metersWanted = on;
        Post(() => { });
    }

    public void Send(UiMessage message) => Post(() => Handle(message));

    /// <summary>Stops all routes and puts every running app back.</summary>
    public void Dispose()
    {
        Post(() => _stopping = true);
        if (_thread.IsAlive)
        {
            _thread.Join();
        }

        _inbox.Dispose();
    }

    private void Post(Action action)
    {
        // A stream or device can still report in while the engine shuts down. Those reports no longer matter.
        try
        {
            _inbox.Add(action);
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void Run()
    {
        using var devices = new MMDeviceEnumerator();
        using var notifications = devices.CreateNotificationClient(useSynchronizationContext: false);
        void Changed() => Post(() => _devicesChangedAt = DateTime.UtcNow);
        notifications.DeviceAdded += (_, _) => Changed();
        notifications.DeviceRemoved += (_, _) => Changed();
        notifications.DeviceStateChanged += (_, _) => Changed();
        notifications.DefaultDeviceChanged += (_, _) => Changed();

        using (_reader = new WindowsReader(_options.RefuseAudibleQuietDevice))
        {
            _devicesReadAt = DateTime.UtcNow;
            while (true)
            {
                if (_inbox.TryTake(out var action, _metersWanted ? MeterStep : IdleStep))
                {
                    do
                    {
                        action();
                    }
                    while (_inbox.TryTake(out action));
                }

                if (_stopping)
                {
                    break;
                }

                Turn();
            }

            Shutdown();
        }
    }

    private void Turn()
    {
        var now = DateTime.UtcNow;
        if (now - _devicesChangedAt > DeviceSettle || now - _devicesReadAt > DeviceRecheck)
        {
            _reader.RefreshDevices();
            _devicesChangedAt = null;
            _devicesReadAt = now;
            _stepNow = true;
        }

        if (_stepNow || now - _lastStep > IdleStep)
        {
            _stepNow = false;
            _lastStep = now;
            Reconcile();
            Publish();
        }

        if (now > _saveAt)
        {
            Save();
        }

        if (_metersWanted)
        {
            PublishMeters();
        }
    }

    private void Reconcile()
    {
        _graph.RemoveFailed(_reader.MarkFault);
        for (var attempt = 0; attempt < MaxReplans; attempt++)
        {
            (_world, var known) = _reader.Read(_editor.Config, _parking);
            if (_editor.Rebind(known) | (_firstRun && _editor.PickQuietDevice(_world)))
            {
                SaveSoon();
            }

            _plan = Planner.Build(_editor.Config, _world);
            var parked = _plan.Parked;
            foreach (var app in _parking.Apps.Where(a => !parked.Contains(a)).ToList())
            {
                _parking.Release(app, _reader.ProcessesOf(app));
            }

            if (_graph.Apply(_plan, _world, _reader.MarkFault, app => _reader.MarkRefused(app, Refusal.Capture)))
            {
                break;
            }
        }

        MoveApps();
        _graph.SetLevels(app => _parking.IsParked(app, _reader.AudioProcessesOf(app)));
    }

    /// <summary>Parks the planned apps, and puts back any that mixr cannot play or Windows will not move.</summary>
    private void MoveApps()
    {
        if (_world.Output(_editor.Config.QuietDevice) is not { } quiet)
        {
            return;
        }

        foreach (var app in _plan.Parked)
        {
            // Until the app opens audio there is nothing to move.
            var processes = _reader.AudioProcessesOf(app);
            if (_graph.Carries(app) && (processes.Count == 0 || _parking.Park(app, processes, quiet.EndpointId)))
            {
                continue;
            }

            _parking.Release(app, _reader.ProcessesOf(app));
            _stepNow = true;

            // An app that is just closing was not refused.
            if (processes.Any(p => Processes.PathOf(p) is not null))
            {
                _reader.MarkRefused(app, Refusal.Move);
            }
        }
    }

    private void Handle(UiMessage message)
    {
        if (message.Seq > 0)
        {
            _seq = message.Seq;
        }

        switch (message)
        {
            case Edit edit:
                _editor.Apply(edit, _world);
                SaveSoon();
                break;

            case UiMessage.FollowWindows follow when !_parking.Apps.Contains(follow.App):
                foreach (var process in _reader.ProcessesOf(follow.App))
                {
                    if (AppOutputPolicy.WriteAll(process, null))
                    {
                        break;
                    }
                }

                break;

            case UiMessage.SetAutostart autostart:
                Autostart.Set(autostart.On);
                break;

            case UiMessage.Ready:
                _lastState = null;
                break;
        }

        _stepNow = true;
    }

    private void Publish()
    {
        var plan = _plan with { Parked = [.. _plan.Parked.Intersect(_parking.Apps)] };
        var state = new StateMessage(_editor.Config, _world, plan, _editor.CanUndo, Autostart.IsOn, _seq);
        var text = Wire.Write(state);
        if (text != _lastState)
        {
            _lastState = text;
            StateChanged?.Invoke(state);
        }
    }

    private void PublishMeters()
    {
        var (apps, endpoints) = _reader.ReadMeters();
        var sources = apps.ToImmutableDictionary(a => new ResolvedSource(SourceKind.App, a.Key).Key, a => a.Value);
        foreach (var source in _plan.Connections.Where(c => c.Runs && c.Source.Kind != SourceKind.App).Select(c => c.Source).Distinct())
        {
            var device = source.Kind == SourceKind.Input ? _world.Input(source.Id) : _world.Output(source.Id);
            sources = sources.SetItem(source.Key, endpoints.GetValueOrDefault(device!.EndpointId));
        }

        var outputs = _world.Outputs.Where(o => endpoints.ContainsKey(o.EndpointId)).ToImmutableDictionary(o => o.Id, o => endpoints[o.EndpointId]);
        MetersRead?.Invoke(new MetersMessage(sources, outputs));
    }

    private void SaveSoon() => _saveAt ??= DateTime.UtcNow + SaveDelay;

    private void Save()
    {
        _saveAt = null;
        _file.Write(_editor.Config);
    }

    private void Shutdown()
    {
        if (_saveAt is not null)
        {
            Save();
        }

        // Apps go back first, so their own sound returns before mixr's copy stops.
        _parking.ReleaseAll();
        _graph.Dispose();
        Log.Write("stopped");
    }
}
