using System.Collections.Immutable;
using Mixr.Core.Routing;

namespace Mixr.Core.Tests;

internal static class Sample
{
    private static readonly string[] OutputNames = ["office", "edifier", "headphones", "quiet", "cable"];

    public static Route Downstairs { get; } = new(
        "downstairs",
        "Music downstairs",
        0,
        true,
        true,
        Match.All,
        [new Test(TestKind.Connected, Flow.Output, "edifier", true)],
        [new SourceRef(SourceKind.App, "spotify.exe")],
        [new Target("edifier", 100, 0), new Target("office", 80, 150)]);

    public static Route MicTo(string output) => Downstairs with
    {
        Id = "mic",
        Tests = [],
        Sources = [new SourceRef(SourceKind.Input, DeviceKeys.Default)],
        Outputs = [new Target(output, 100, 0)],
    };

    public static Route CopyOf(string output, string to) => MicTo(to) with
    {
        Id = "copy",
        Sources = [new SourceRef(SourceKind.Playback, output)],
    };

    public static Config Config(params Route[] routes) =>
        Mixr.Core.Routing.Config.Empty with { QuietDevice = "quiet", Routes = [.. routes] };

    public static World World(string? without = null) => new(
        [.. OutputNames.Select(id => Device(id) with { Connected = id != without })],
        [Device("mic"), Device("cable-out") with { CableFrom = "cable" }],
        "office",
        "mic",
        [new App("spotify.exe", "Spotify", true, false, null, [1]), new App("chrome.exe", "Chrome", true, false, null, [2])]);

    private static Device Device(string id) => new(id, $"{{{id}}}", $"Speakers ({id})", id, true);
}
