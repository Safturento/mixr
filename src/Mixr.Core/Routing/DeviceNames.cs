using System.Collections.Immutable;
using System.Text.RegularExpressions;

namespace Mixr.Core.Routing;

/// <summary>An audio endpoint as Windows lists it, before mixr matches it to the config.</summary>
/// <param name="SysName">Such as "Microphone (6- ATR2500x-USB Microphone)".</param>
/// <param name="Hardware">The part in brackets: "6- ATR2500x-USB Microphone".</param>
public sealed record Endpoint(string Id, Flow Flow, string SysName, string Hardware, bool Active, bool Held, bool Bluetooth);

public static partial class DeviceNames
{
    private static readonly string[] VirtualMarks =
        ["virtual", "vb-audio", "voicemeeter", "steam streaming", "sonar"];

    /// <summary>Drops the "6- " Windows adds when a device moves to another port.</summary>
    public static string Plain(string name) => PortPrefix().Replace(name, "");

    /// <summary>Turns the Windows list into devices with stable keys, and updates known devices that got a new id.</summary>
    public static (ImmutableArray<Device> Outputs, ImmutableArray<Device> Inputs, ImmutableArray<KnownDevice> Known) Identify(
        IReadOnlyList<Endpoint> endpoints, ImmutableArray<KnownDevice> known)
    {
        var keys = new Dictionary<string, string>();
        var present = endpoints.Select(e => e.Id).ToHashSet();
        var updated = known.ToBuilder();
        for (var i = 0; i < known.Length; i++)
        {
            var device = known[i];
            if (!present.Contains(device.EndpointId))
            {
                // Two devices with the same name are not guessed between: the device stays missing.
                var twins = known.Count(k => k.Flow == device.Flow && k.PlainName == device.PlainName && !present.Contains(k.EndpointId));
                var matches = endpoints
                    .Where(e => e.Flow == device.Flow && Plain(e.SysName) == device.PlainName && updated.All(k => k.EndpointId != e.Id))
                    .ToList();
                if (matches.Count == 1 && twins == 1)
                {
                    updated[i] = device = device with { EndpointId = matches[0].Id };
                }
            }

            keys.TryAdd(device.EndpointId, device.Key);
        }

        // The first id of a device doubles as its key. When that device moved on to a new id and the old one
        // shows up again, the old one needs a key of its own.
        foreach (var endpoint in endpoints.Where(e => !keys.ContainsKey(e.Id)))
        {
            var key = endpoint.Id;
            while (known.Any(k => k.Key == key))
            {
                key += "*";
            }

            keys[endpoint.Id] = key;
        }

        var devices = endpoints.ToLookup(e => e.Flow, e => ToDevice(e, endpoints, keys));
        var missing = updated.Where(k => !present.Contains(k.EndpointId))
            .ToLookup(k => k.Flow, k => new Device(k.Key, k.EndpointId, k.PlainName, Short(k.PlainName), false));
        return (
            [.. devices[Flow.Output], .. missing[Flow.Output]],
            [.. devices[Flow.Input], .. missing[Flow.Input]],
            updated.ToImmutable());
    }

    private static Device ToDevice(Endpoint endpoint, IReadOnlyList<Endpoint> all, Dictionary<string, string> keys)
    {
        var plain = Plain(endpoint.SysName);
        var shortName = Plain(endpoint.Hardware);
        var ambiguous = all.Any(o => o != endpoint && o.Flow == endpoint.Flow && Plain(o.Hardware) == shortName);
        var isVirtual = IsVirtual(endpoint);
        return new Device(
            keys[endpoint.Id],
            endpoint.Id,
            endpoint.SysName,
            ambiguous ? plain : shortName,
            endpoint.Active,
            endpoint.Held,
            isVirtual,
            endpoint.Bluetooth,
            isVirtual && endpoint.Flow == Flow.Input ? CableSource(endpoint, all, keys) : null);
    }

    /// <summary>A virtual cable is one output and one input that share a driver name.</summary>
    private static string? CableSource(Endpoint input, IReadOnlyList<Endpoint> all, Dictionary<string, string> keys)
    {
        var twins = all.Where(e => e.Hardware == input.Hardware).ToLookup(e => e.Flow);
        return twins[Flow.Output].Count() == 1 && twins[Flow.Input].Count() == 1
            ? keys[twins[Flow.Output].Single().Id]
            : null;
    }

    private static bool IsVirtual(Endpoint endpoint) =>
        VirtualMarks.Any(mark => endpoint.SysName.Contains(mark, StringComparison.OrdinalIgnoreCase));

    private static string Short(string plainName)
    {
        var match = Brackets().Match(plainName);
        return match.Success ? match.Groups[1].Value : plainName;
    }

    [GeneratedRegex(@"(?<=^|\()\d+- ")]
    private static partial Regex PortPrefix();

    [GeneratedRegex(@"\((.+)\)$")]
    private static partial Regex Brackets();
}
