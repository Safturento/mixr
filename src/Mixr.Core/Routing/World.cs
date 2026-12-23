using System.Collections.Immutable;

namespace Mixr.Core.Routing;

/// <summary>What Windows reports right now.</summary>
/// <param name="QuietBlocker">Why the quiet device would be audible, such as Voicemeeter running. Null when it is safe.</param>
public sealed record World(
    ImmutableArray<Device> Outputs,
    ImmutableArray<Device> Inputs,
    string? DefaultOut,
    string? DefaultIn,
    ImmutableArray<App> Apps,
    string? QuietBlocker = null)
{
    public Device? Output(string? id) => Find(Outputs, id);

    public Device? Input(string? id) => Find(Inputs, id);

    public App? App(string id) => Apps.FirstOrDefault(a => a.Id == id);

    public Device? Device(Flow flow, string? id) => flow == Flow.Output ? Output(id) : Input(id);

    public string? DefaultOf(Flow flow) => flow == Flow.Output ? DefaultOut : DefaultIn;

    private static Device? Find(ImmutableArray<Device> devices, string? id) =>
        id is null ? null : devices.FirstOrDefault(d => d.Id == id);
}

/// <param name="Id">The device key used in config.</param>
/// <param name="EndpointId">The Windows id, needed to open the device.</param>
/// <param name="SysName">The full Windows name, such as "Headphones (EDIFIER R1700BTs)".</param>
/// <param name="Held">Another app has exclusive use of the device.</param>
/// <param name="CableFrom">For the recording side of a virtual cable, the output whose sound it carries.</param>
public sealed record Device(
    string Id,
    string EndpointId,
    string SysName,
    string Name,
    bool Connected,
    bool Held = false,
    bool Virtual = false,
    bool Bluetooth = false,
    string? CableFrom = null);

/// <param name="Muted">Muted or at zero in the Windows mixer. Its capture is silent too.</param>
/// <param name="OwnOutput">The output chosen for this app in Windows settings, or null when it follows the default.</param>
/// <param name="Roots">The top process of each running copy. Capturing one includes its child processes.</param>
/// <param name="Refusal">What Windows just refused to let mixr do with this app.</param>
public sealed record App(
    string Id,
    string Name,
    bool Playing,
    bool Muted,
    string? OwnOutput,
    ImmutableArray<uint> Roots,
    Refusal Refusal = Refusal.None);

public enum Refusal
{
    None,

    /// <summary>The app stays on its own output. Copies of its sound still work.</summary>
    Move,

    /// <summary>Its sound cannot be copied either.</summary>
    Capture,
}
