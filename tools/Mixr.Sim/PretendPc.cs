using System.Collections.Immutable;
using System.Text.Json;
using Mixr.Core;
using Mixr.Core.Routing;
using Mixr.Core.Updates;
using Route = Mixr.Core.Routing.Route;

namespace Mixr.Sim;

internal sealed class PretendPc
{
    private static readonly Version Running = new(0, 1, 42);
    private static readonly Version Next = new(0, 1, 43);

    private readonly ConfigEditor _editor;
    private readonly Lock _gate = new();
    private World _world;
    private UpdateState _update = new(UpdatePhase.Current, Running);
    private bool _autostart;
    private int _seq;

    public PretendPc(string scene)
    {
        _world = new World(
            [
                Output("focusrite", "Speakers", "Focusrite USB Audio"),
                Output("edifier", "Headphones", "EDIFIER R1700BTs") with { Bluetooth = true },
                Output("headset", "Headphones", "WH-1000XM4") with { Bluetooth = true, Connected = false },
                Output("cable", "CABLE Input", "VB-Audio Virtual Cable") with { Virtual = true },
                Output("quiet", "VoiceMeeter Input", "VB-Audio VoiceMeeter VAIO") with { Virtual = true },
            ],
            [
                Output("atr", "Microphone", "ATR2500x-USB Microphone"),
                Output("cable-out", "CABLE Output", "VB-Audio Virtual Cable") with { Virtual = true, CableFrom = "cable" },
            ],
            "focusrite",
            "atr",
            [
                new App("spotify.exe", "Spotify", true, false, null, [1]),
                new App("firefox.exe", "Firefox", true, false, null, [2]),
                new App("discord.exe", "Discord", false, false, null, [3]),
            ]);

        var downstairs = Route("downstairs", 0, "Music downstairs", App("spotify.exe"), new("edifier", 100, 0), new("focusrite", 80, 150)) with
        {
            Tests = [new Test(TestKind.Connected, Flow.Output, "edifier", true)],
        };
        var calls = Route("calls", 1, "Calls on headphones", App("discord.exe"), new Target("headset", 100, 0)) with
        {
            Tests = [new Test(TestKind.Connected, Flow.Output, "headset", true)],
        };
        var mic = Route("mic", 2, "Mic to virtual cable", new(SourceKind.Input, DeviceKeys.Default), new Target("cable", 100, 0)) with { Enabled = false };
        ImmutableArray<Route> routes = [downstairs, calls, mic];

        switch (scene)
        {
            case "empty":
                routes = [];
                Do("connect", "edifier", false);
                break;
            case "missing":
                routes = [downstairs with { Tests = [] }, calls, mic];
                Do("connect", "edifier", false);
                break;
            case "held":
                Do("hold", "focusrite", true);
                break;
            case "refused":
                _world = _world with { Apps = [.. _world.Apps.Select(a => a.Id == "spotify.exe" ? a with { Refusal = Refusal.Capture } : a)] };
                break;
            case "loop":
                routes =
                [
                    downstairs,
                    Route("there", 3, "Office copy downstairs", new(SourceKind.Playback, "focusrite"), new Target("edifier", 100, 0)),
                    Route("back", 4, "Downstairs copy to office", new(SourceKind.Playback, "edifier"), new Target("focusrite", 100, 0)),
                ];
                break;
            case "overlap":
                Do("connect", "headset", true);
                routes =
                [
                    downstairs,
                    Route("late", 3, "Late night", App("spotify.exe"), new("headset", 100, 0), new("focusrite", 30, 0)) with
                    {
                        Sources = [App("spotify.exe"), App("discord.exe")],
                    },
                    mic,
                ];
                break;
            case "beside":
                routes = [downstairs with { Name = "House-wide", Only = false, Outputs = [new(DeviceKeys.Default, 100, 0), new("edifier", 100, 0)] }, calls, mic];
                break;
            case "ready":
                Do("update", "ready", false);
                break;
            case "didnotinstall":
                Do("update", "didNotInstall", false);
                break;
            case "voicemeeter":
                _world = _world with
                {
                    QuietBlocker = "Voicemeeter is running, so you would hear this device. Close Voicemeeter or pick another one.",
                    Apps = [.. _world.Apps.Select(a => a.Id == "spotify.exe" ? a with { OwnOutput = "quiet" } : a)],
                };
                break;
        }

        var names = ImmutableDictionary<string, string>.Empty.Add("focusrite", "Office speakers").Add("edifier", "Edifier downstairs");
        _editor = new ConfigEditor(new Config(false, "quiet", routes, [], names), TimeProvider.System);
    }

    public void Handle(UiMessage message)
    {
        lock (_gate)
        {
            if (message.Seq > 0)
            {
                _seq = message.Seq;
            }

            switch (message)
            {
                case Edit edit:
                    _editor.Apply(edit, _world);
                    break;
                case UiMessage.SetAutostart autostart:
                    _autostart = autostart.On;
                    break;
                case UiMessage.FollowWindows follow:
                    _world = _world with { Apps = [.. _world.Apps.Select(a => a.Id == follow.App ? a with { OwnOutput = null } : a)] };
                    break;
            }
        }
    }

    public void Do(string action, JsonElement message) =>
        Do(action, message.GetProperty("id").GetString()!, message.TryGetProperty("on", out var on) && on.GetBoolean());

    public StateMessage State()
    {
        lock (_gate)
        {
            return new StateMessage(_editor.Config, _world, Planner.Build(_editor.Config, _world), _editor.CanUndo, _autostart, _seq, _update);
        }
    }

    public MetersMessage Meters()
    {
        var plan = State().Plan;
        var time = Environment.TickCount64 / 1000.0;
        float Wave(string key) => (float)Math.Clamp(0.2 + (0.15 * Math.Sin((time * 7) + key.Length)) + (0.1 * Math.Sin(time * 17)), 0.01, 1);
        var sounding = plan.Connections.Where(c => c.Sounding).ToList();
        return new MetersMessage(
            sounding.Select(c => c.Source.Key).Distinct().ToImmutableDictionary(k => k, Wave),
            sounding.Select(c => c.Device!).Distinct().ToImmutableDictionary(k => k, Wave));
    }

    private static Device Output(string id, string kind, string hardware) => new(id, id, $"{kind} ({hardware})", hardware, true);

    private static SourceRef App(string id) => new(SourceKind.App, id);

    private static Route Route(string id, int color, string name, SourceRef source, params ImmutableArray<Target> outputs) =>
        new(id, name, color, true, true, Match.All, [], [source], outputs);

    private void Do(string action, string id, bool on)
    {
        lock (_gate)
        {
            if (action == "update")
            {
                _update = id switch
                {
                    "development" => new UpdateState(UpdatePhase.Development, UpdateState.DevelopmentVersion),
                    "current" => new UpdateState(UpdatePhase.Current, Running),
                    "couldNotCheck" => new UpdateState(UpdatePhase.CouldNotCheck, Running),
                    "downloading" => new UpdateState(UpdatePhase.Downloading, Running, Next),
                    "ready" => new UpdateState(UpdatePhase.Ready, Running, Next),
                    "installing" => new UpdateState(UpdatePhase.Installing, Running, Next),
                    "didNotInstall" => new UpdateState(UpdatePhase.DidNotInstall, Running, Next),
                    _ => throw new ArgumentOutOfRangeException(nameof(id)),
                };
                return;
            }

            _world = action switch
            {
                "connect" => _world with { Outputs = Change(_world.Outputs, id, d => d with { Connected = on }), Inputs = Change(_world.Inputs, id, d => d with { Connected = on }) },
                "hold" => _world with { Outputs = Change(_world.Outputs, id, d => d with { Held = on }) },
                "defaultOut" => _world with { DefaultOut = id },
                "play" => _world with { Apps = [.. _world.Apps.Select(a => a.Id == id ? a with { Playing = on } : a)] },
                "remove" => _world with { Outputs = _world.Outputs.RemoveAll(d => d.Id == id) },
                "close" => _world with { Apps = _world.Apps.RemoveAll(a => a.Id == id) },
                _ => throw new ArgumentOutOfRangeException(nameof(action)),
            };
        }
    }

    private static ImmutableArray<Device> Change(ImmutableArray<Device> devices, string id, Func<Device, Device> change) =>
        [.. devices.Select(d => d.Id == id ? change(d) : d)];
}
