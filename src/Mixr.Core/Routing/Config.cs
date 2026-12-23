using System.Collections.Immutable;

namespace Mixr.Core.Routing;

public enum Flow
{
    Output,
    Input,
}

public enum SourceKind
{
    /// <summary>One program. The id is its file name in lower case, such as "spotify.exe".</summary>
    App,

    /// <summary>A microphone or the recording side of a virtual cable.</summary>
    Input,

    /// <summary>Everything an output is playing.</summary>
    Playback,
}

public enum TestKind
{
    Connected,
    Default,
}

public enum Match
{
    All,
    Any,
}

/// <summary>What the user wrote. Everything mixr does follows from this and from what Windows reports.</summary>
/// <param name="QuietDevice">Output nobody listens to. Replaced apps play there while mixr plays the copy.</param>
/// <param name="Routes">List order settles clashes: the higher route sets level and delay.</param>
/// <param name="Devices">Devices the config mentions, with enough detail to find them again after a re-plug.</param>
/// <param name="Names">The user's own names, by device key.</param>
public sealed record Config(
    bool Paused,
    string? QuietDevice,
    ImmutableArray<Route> Routes,
    ImmutableArray<KnownDevice> Devices,
    ImmutableDictionary<string, string> Names)
{
    public static Config Empty { get; } = new(false, null, [], [], ImmutableDictionary<string, string>.Empty);
}

/// <param name="Only">True when apps in this route leave their normal output and play only on the outputs here.</param>
public sealed record Route(
    string Id,
    string? Name,
    int Color,
    bool Enabled,
    bool Only,
    Match Match,
    ImmutableArray<Test> Tests,
    ImmutableArray<SourceRef> Sources,
    ImmutableArray<Target> Outputs);

/// <param name="Id">An app id, a device key, or <see cref="DeviceKeys.Default"/>.</param>
public sealed record SourceRef(SourceKind Kind, string Id);

/// <param name="Device">A device key or <see cref="DeviceKeys.Default"/>.</param>
/// <param name="Level">0 to 100.</param>
/// <param name="Delay">Milliseconds, 0 to 2000.</param>
public sealed record Target(string Device, int Level, int Delay);

/// <summary>A condition: a device is (or is not) connected, or is (or is not) the Windows default.</summary>
public sealed record Test(TestKind Kind, Flow Flow, string Device, bool Is);

/// <summary>
/// Ties a stable key to a Windows device. Windows can give a device a new endpoint id and a new
/// "6- " prefix when it is plugged into another port, so the plain name is kept as well.
/// </summary>
public sealed record KnownDevice(string Key, Flow Flow, string EndpointId, string PlainName);

public static class DeviceKeys
{
    /// <summary>Follows whatever Windows currently uses as its default.</summary>
    public const string Default = "default";
}
