using System.Collections.Immutable;
using System.Runtime.InteropServices;
using Mixr.Core.Routing;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace Mixr.Windows;

/// <summary>Builds a <see cref="World"/> from what Windows reports. Used by one thread only.</summary>
internal sealed class WindowsReader : IDisposable
{
    private static readonly PropertyKey EnumeratorName = new(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 24);
    private static readonly TimeSpan RetryHeld = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan RetryRefused = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan StillPlaying = TimeSpan.FromSeconds(2);

    private readonly MMDeviceEnumerator _enumerator = new();
    private readonly bool _refuseAudibleQuietDevice;
    private readonly Dictionary<string, Fault> _faults = [];
    private readonly Dictionary<string, SeenApp> _seen = [];
    private readonly Dictionary<string, (Refusal What, DateTime At)> _refusals = [];

    private List<Endpoint> _endpoints = [];
    private Dictionary<string, MMDevice> _active = [];
    private List<Session> _sessions = [];
    private string? _defaultOutput;
    private string? _defaultInput;

    /// <param name="refuseAudibleQuietDevice">Off only in tests, which use tones too quiet to hear.</param>
    public WindowsReader(bool refuseAudibleQuietDevice)
    {
        _refuseAudibleQuietDevice = refuseAudibleQuietDevice;
        RefreshDevices();
    }

    public Processes Processes { get; private set; } = Processes.Snapshot();

    /// <summary>Reads the device list again. Slower than <see cref="Read"/>, so only after Windows reports a change.</summary>
    public void RefreshDevices()
    {
        var endpoints = new List<Endpoint>();
        var active = new Dictionary<string, MMDevice>();
        foreach (var device in _enumerator.EnumerateAudioEndPoints(DataFlow.All, DeviceState.Active | DeviceState.Disabled | DeviceState.Unplugged))
        {
            // A device can vanish between being listed and being read. The change notification brings us back.
            try
            {
                var isActive = device.State == DeviceState.Active;
                endpoints.Add(new Endpoint(
                    device.ID,
                    device.DataFlow == DataFlow.Capture ? Flow.Input : Flow.Output,
                    device.FriendlyName,
                    device.DeviceFriendlyName,
                    isActive,
                    false,
                    IsBluetooth(device)));
                if (isActive)
                {
                    active[device.ID] = device;
                }
            }
            catch (COMException e)
            {
                Log.Write($"skipped a device that could not be read: 0x{e.HResult:X8}");
            }
        }

        _endpoints = endpoints;
        _active = active;
        foreach (var gone in _faults.Keys.Where(id => !active.ContainsKey(id)).ToList())
        {
            _faults.Remove(gone);
        }
    }

    /// <summary>Remembers that a device refused to open, so the next plan works around it.</summary>
    public void MarkFault(string endpointId, int code) => _faults[endpointId] = new Fault(code, DateTime.UtcNow);

    /// <summary>Remembers that Windows would not hand over an app, so the next plans work around it for a while.</summary>
    public void MarkRefused(string app, Refusal what)
    {
        Log.Write($"Windows refused: {what} {app}");
        _refusals[app] = (what, DateTime.UtcNow);
    }

    public (World World, ImmutableArray<KnownDevice> Known) Read(Config config, Parking parking)
    {
        RetryFaults();
        _defaultOutput = DefaultOf(DataFlow.Render);
        _defaultInput = DefaultOf(DataFlow.Capture);
        Processes = Processes.Snapshot();
        ReadSessions();

        var endpoints = _endpoints
            .Select(e => _faults.TryGetValue(e.Id, out var fault)
                ? Hresults.IsHeld(fault.Code) ? e with { Held = true } : e with { Active = false }
                : e)
            .ToList();
        var (outputs, inputs, known) = DeviceNames.Identify(endpoints, config.Devices);
        string? Key(ImmutableArray<Device> devices, string? endpointId) => devices.FirstOrDefault(d => d.EndpointId == endpointId)?.Id;

        var world = new World(
            outputs,
            inputs,
            Key(outputs, _defaultOutput),
            Key(inputs, _defaultInput),
            [.. ReadApps(config, parking, endpointId => Key(outputs, endpointId))]);
        return (world with { QuietBlocker = FindQuietBlocker(world, config) }, known);
    }

    /// <summary>Loudness of every app and active device right now.</summary>
    public (Dictionary<string, float> Apps, Dictionary<string, float> Endpoints) ReadMeters()
    {
        var apps = new Dictionary<string, float>();
        foreach (var session in _sessions)
        {
            var peak = Quietly(() => session.Control.AudioMeterInformation.MasterPeakValue);
            apps[session.App] = Math.Max(apps.GetValueOrDefault(session.App), peak);
        }

        return (apps, _active.ToDictionary(d => d.Key, d => Quietly(() => d.Value.AudioMeterInformation.MasterPeakValue)));
    }

    public IReadOnlyList<uint> ProcessesOf(string app) =>
        [.. AudioProcessesOf(app).Union(Processes.Running(app))];

    /// <summary>The app's processes that have opened audio.</summary>
    public IReadOnlyList<uint> AudioProcessesOf(string app) =>
        [.. _sessions.Where(s => s.App == app).Select(s => s.Process).Distinct()];

    public void Dispose() => _enumerator.Dispose();

    private static bool IsBluetooth(MMDevice device) =>
        device.Properties.Contains(EnumeratorName)
        && device.Properties[EnumeratorName].Value is string name
        && name.StartsWith("BTH", StringComparison.OrdinalIgnoreCase);

    private static T? Quietly<T>(Func<T> read)
    {
        try
        {
            return read();
        }
        catch (COMException)
        {
            // The device or session ended since it was listed.
            return default;
        }
    }

    private string? DefaultOf(DataFlow flow) =>
        _enumerator.TryGetDefaultAudioEndpoint(flow, Role.Multimedia, out var device) ? device.ID : null;

    private void RetryFaults()
    {
        var due = _faults.Where(f => DateTime.UtcNow - f.Value.At > RetryHeld).Select(f => f.Key).ToList();
        foreach (var id in due)
        {
            var code = _active.TryGetValue(id, out var device) ? Probe(device) : 0;
            if (code == 0)
            {
                _faults.Remove(id);
            }
            else
            {
                MarkFault(id, code);
            }
        }
    }

    /// <summary>Opens and closes the device without playing anything.</summary>
    private static int Probe(MMDevice device)
    {
        try
        {
            using var client = device.CreateAudioClient();
            client.Initialize(AudioClientShareMode.Shared, AudioClientStreamFlags.None, 0, 0, client.MixFormat, Guid.Empty);
            return 0;
        }
        catch (Exception e) when (e.HResult < 0)
        {
            return e.HResult;
        }
    }

    private void ReadSessions()
    {
        var sessions = new List<Session>();
        foreach (var (_, device) in _active.Where(d => d.Value.DataFlow == DataFlow.Render))
        {
            var list = Quietly(() =>
            {
                device.AudioSessionManager.RefreshSessions();
                return device.AudioSessionManager.Sessions;
            });
            for (var i = 0; i < (list?.Count ?? 0); i++)
            {
                var control = list![i];
                var process = Quietly(() => control.GetProcessID);
                var state = Quietly(() => control.State);
                if (process != 0 && process != Environment.ProcessId && state != AudioSessionState.AudioSessionStateExpired && Processes.AppOf(process) is { } app)
                {
                    sessions.Add(new Session(app, process, control));
                }
            }
        }

        _sessions = sessions;
    }

    private IEnumerable<App> ReadApps(Config config, Parking parking, Func<string?, string?> keyOf)
    {
        var now = DateTime.UtcNow;
        var bySession = _sessions.ToLookup(s => s.App);
        foreach (var app in bySession)
        {
            if (!_seen.ContainsKey(app.Key))
            {
                _seen[app.Key] = new SeenApp(Processes.DisplayName(app.First().Process, app.Key));
            }
        }

        // An app in a route is watched before it first plays, so its opening second is routed too.
        var routed = config.Routes.SelectMany(r => r.Sources).Where(s => s.Kind == SourceKind.App).Select(s => s.Id);
        foreach (var id in _seen.Keys.Union(routed).Order(StringComparer.Ordinal))
        {
            ImmutableArray<uint> roots = [.. Processes.Roots(id)];
            if (roots.IsEmpty)
            {
                continue;
            }

            if (!_seen.TryGetValue(id, out var seen))
            {
                _seen[id] = seen = new SeenApp(Processes.DisplayName(roots[0], id));
            }

            var sessions = bySession[id].ToList();
            if (sessions.Any(s => Quietly(() => s.Control.AudioMeterInformation.MasterPeakValue) > 0))
            {
                seen.LastLoud = now;
            }

            yield return new App(
                id,
                seen.Name,
                now - seen.LastLoud < StillPlaying,
                sessions.Count > 0 && sessions.All(s => Quietly(() => s.Control.SimpleAudioVolume is { } v && (v.Mute || v.Volume == 0))),
                keyOf(parking.OwnOutput(id, ProcessesOf(id))),
                roots,
                _refusals.TryGetValue(id, out var refusal) && now - refusal.At < RetryRefused ? refusal.What : Refusal.None);
        }
    }

    private string? FindQuietBlocker(World world, Config config)
    {
        if (!AppOutputPolicy.Supported)
        {
            return "This version of Windows does not let mixr move apps.";
        }

        var quiet = world.Output(config.QuietDevice);
        var voicemeeterDevice = quiet?.SysName.Contains("voicemeeter", StringComparison.OrdinalIgnoreCase) ?? false;
        return _refuseAudibleQuietDevice && voicemeeterDevice && Processes.IsRunning(app => app.StartsWith("voicemeeter", StringComparison.Ordinal))
            ? "Voicemeeter is running, so you would hear this device. Close Voicemeeter or pick another one."
            : null;
    }

    private sealed record Fault(int Code, DateTime At);

    private sealed record Session(string App, uint Process, AudioSessionControl Control);

    private sealed class SeenApp(string name)
    {
        public string Name { get; } = name;

        public DateTime LastLoud { get; set; }
    }
}
