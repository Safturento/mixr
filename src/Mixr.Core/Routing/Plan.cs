using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Mixr.Core.Routing;

public enum Gate
{
    Off,
    Paused,
    Waiting,
    Active,
}

public enum RouteState
{
    Off,
    Paused,
    Waiting,
    Incomplete,

    /// <summary>None of its connections can work.</summary>
    Stuck,

    /// <summary>Ready, but the app is closed or the microphone is unplugged.</summary>
    Absent,
    Silent,
    Playing,
}

public enum ConnectionStatus
{
    Ok,
    Inactive,
    Missing,
    Held,
    Loop,

    /// <summary>Another connection already plays this source on this device and sets its level and delay.</summary>
    Covered,

    /// <summary>The app plays here by itself, so a copy would double it.</summary>
    Already,

    /// <summary>The app cannot be taken off its own output because there is no usable quiet device.</summary>
    NoQuiet,

    /// <summary>Windows does not let mixr capture or move the app.</summary>
    Refused,
}

/// <param name="Homes">The apps mixr moves, each with the output it moves to: the quiet device, or one it plays on directly.</param>
public sealed record Plan(
    ImmutableDictionary<string, RouteReport> Routes,
    ImmutableArray<Connection> Connections,
    ImmutableSortedDictionary<string, string> Homes,
    bool QuietReady)
{
    /// <summary>
    /// A route has sound right now, so stopping mixr would cut it off or move it. Sound that mixr leaves alone does not
    /// count, and neither does an app that has a session but is silent. A microphone counts as sound whenever it is routed.
    /// </summary>
    [JsonIgnore]
    public bool CarriesSound => Connections.Any(c => c.Sounding && (c.Runs || c.Direct));
}

/// <param name="Tests">Whether each of the route's conditions holds, in order.</param>
/// <param name="Echo">Apps that reach a device twice: directly, and inside a copy of another device.</param>
public sealed record RouteReport(Gate Gate, RouteState State, ImmutableArray<bool> Tests, ImmutableArray<Echo> Echo);

public sealed record Echo(string App, string Device);

/// <summary>A source after Windows defaults are looked up. The id is null when there is no default device.</summary>
public sealed record ResolvedSource(SourceKind Kind, string? Id)
{
    public string Key => $"{Kind.ToString().ToLowerInvariant()}:{Id}";
}

/// <param name="Route">A route id, or <see cref="Windows"/> for sound mixr leaves alone.</param>
/// <param name="Device">The output key after looking up the default. Null when there is no default output.</param>
/// <param name="Asked">What the route says, which can be "default".</param>
/// <param name="Only">The app should leave its own output.</param>
/// <param name="Present">The app is open or the input is connected.</param>
/// <param name="CoveredBy">Index of the connection that wins when the status is Covered.</param>
/// <param name="Direct">Windows plays the app here itself, without a copy.</param>
/// <param name="Late">Milliseconds until the sound is heard here. More than the delay when a copy cannot be ready sooner.</param>
public sealed record Connection(
    string Route,
    ResolvedSource Source,
    string? Device,
    string Asked,
    int Level,
    int Delay,
    bool Only,
    ConnectionStatus Status,
    bool Present = false,
    bool Sounding = false,
    int? CoveredBy = null,
    bool Direct = false,
    int Late = 0)
{
    public const string Windows = "windows";

    /// <summary>mixr plays a copy here.</summary>
    [JsonIgnore]
    public bool Runs => Status == ConnectionStatus.Ok && Present && !Direct && Route != Windows;
}
