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

    /// <summary>No source or no output chosen yet.</summary>
    Incomplete,

    /// <summary>None of its connections can work.</summary>
    Stuck,

    /// <summary>Ready, but the app is closed or the microphone is unplugged.</summary>
    Absent,

    /// <summary>Connected, with nothing making sound.</summary>
    Silent,
    Playing,
}

public enum ConnectionStatus
{
    Ok,

    /// <summary>The route is off, paused or waiting.</summary>
    Inactive,
    Missing,
    Held,

    /// <summary>Would feed a device back into itself.</summary>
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

/// <summary>What should be running. The engine makes it so and the UI draws it.</summary>
public sealed record Plan(
    ImmutableDictionary<string, RouteReport> Routes,
    ImmutableArray<Connection> Connections,
    ImmutableArray<string> Parked,
    bool QuietReady);

/// <param name="Tests">Whether each of the route's conditions holds, in order.</param>
/// <param name="Echo">Apps that reach a device twice: directly, and inside a copy of another device.</param>
public sealed record RouteReport(Gate Gate, RouteState State, ImmutableArray<bool> Tests, ImmutableArray<Echo> Echo);

public sealed record Echo(string App, string Device);

/// <summary>A source after Windows defaults are looked up. The id is null when there is no default device.</summary>
public sealed record ResolvedSource(SourceKind Kind, string? Id)
{
    public string Key => $"{Kind.ToString().ToLowerInvariant()}:{Id}";
}

/// <summary>One source on one output, with the route that asked for it.</summary>
/// <param name="Route">A route id, or <see cref="Windows"/> for sound mixr leaves alone.</param>
/// <param name="Device">The output key after looking up the default. Null when there is no default output.</param>
/// <param name="Asked">What the route says, which can be "default".</param>
/// <param name="Only">The app should leave its own output.</param>
/// <param name="Present">The app is open or the input is connected.</param>
/// <param name="Sounding">Audio is passing through now.</param>
/// <param name="CoveredBy">Index of the connection that wins when the status is Covered.</param>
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
    int? CoveredBy = null)
{
    public const string Windows = "windows";

    [JsonIgnore]
    public bool Runs => Status == ConnectionStatus.Ok && Present && Route != Windows;
}
