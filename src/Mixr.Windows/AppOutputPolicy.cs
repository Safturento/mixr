using System.Runtime.InteropServices;

namespace Mixr.Windows;

/// <summary>
/// Reads and sets the output Windows uses for one app, the same setting as Settings, Sound, Volume mixer.
/// The interface is undocumented. Its shape comes from the EarTrumpet project and works on Windows 11 22631.
/// Windows remembers the setting by program path, also after mixr and the app close.
/// </summary>
internal static unsafe class AppOutputPolicy
{
    /// <summary>Console, multimedia and communications.</summary>
    public const int RoleCount = 3;

    private const string ClassName = "Windows.Media.Internal.AudioPolicyConfig";
    private const string DevicePrefix = @"\\?\SWD#MMDEVAPI#";
    private const string RenderSuffix = "#{e6327cad-dcec-4949-ae8a-991e976a79d2}";
    private const int RenderFlow = 0;

    // Slots after the 6 of IInspectable and 19 methods mixr does not use.
    private const int SetSlot = 25;
    private const int GetSlot = 26;

    // Windows 11 and late Windows 10 first, then older Windows 10.
    private static readonly Guid[] InterfaceIds =
        [new("ab3d4648-e242-459f-b02f-541c70306324"), new("2a59116d-6c4f-45e0-a74f-707e3fef9258")];

    private static readonly nint Factory = FindFactory();

    public static bool Supported => Factory != 0;

    /// <summary>Returns the endpoint ids chosen for this app by role, null meaning it follows the default. Null when Windows refuses.</summary>
    public static string?[]? Read(uint processId)
    {
        if (!Supported)
        {
            return null;
        }

        var roles = new string?[RoleCount];
        for (var role = 0; role < RoleCount; role++)
        {
            nint text = 0;
            var get = (delegate* unmanaged<nint, uint, int, int, nint*, int>)(*(void***)Factory)[GetSlot];
            if (get(Factory, processId, RenderFlow, role, &text) < 0)
            {
                return null;
            }

            roles[role] = Unwrap(text);
        }

        return roles;
    }

    /// <summary>Applies an endpoint id to one role. Null follows the default. Windows moves running streams at once.</summary>
    /// <returns>False when Windows refuses, which it does for a process that never opened audio or has exited.</returns>
    public static bool Write(uint processId, int role, string? endpointId)
    {
        if (!Supported)
        {
            return false;
        }

        nint text = 0;
        if (endpointId is not null)
        {
            var path = DevicePrefix + endpointId + RenderSuffix;
            Marshal.ThrowExceptionForHR(WindowsCreateString(path, path.Length, out text));
        }

        var set = (delegate* unmanaged<nint, uint, int, int, nint, int>)(*(void***)Factory)[SetSlot];
        var result = set(Factory, processId, RenderFlow, role, text);
        _ = WindowsDeleteString(text);
        return result >= 0;
    }

    /// <returns>False when Windows refuses. Some roles can then be set.</returns>
    public static bool WriteAll(uint processId, string? endpointId) =>
        Enumerable.Range(0, RoleCount).All(role => Write(processId, role, endpointId));

    private static string? Unwrap(nint text)
    {
        var characters = WindowsGetStringRawBuffer(text, out var length);
        var path = new string(characters, 0, (int)length);
        _ = WindowsDeleteString(text);
        if (path.Length == 0)
        {
            return null;
        }

        var start = path.StartsWith(DevicePrefix, StringComparison.OrdinalIgnoreCase) ? DevicePrefix.Length : 0;
        var end = path.LastIndexOf('#');
        return end > start ? path[start..end] : path[start..];
    }

    private static nint FindFactory()
    {
        if (WindowsCreateString(ClassName, ClassName.Length, out var name) < 0)
        {
            return 0;
        }

        try
        {
            foreach (var id in InterfaceIds)
            {
                if (RoGetActivationFactory(name, id, out var factory) >= 0)
                {
                    return factory;
                }
            }

            return 0;
        }
        finally
        {
            _ = WindowsDeleteString(name);
        }
    }

    [DllImport("combase.dll")]
    private static extern int RoGetActivationFactory(nint className, in Guid interfaceId, out nint factory);

    [DllImport("combase.dll", CharSet = CharSet.Unicode)]
    private static extern int WindowsCreateString(string text, int length, out nint result);

    [DllImport("combase.dll")]
    private static extern int WindowsDeleteString(nint text);

    [DllImport("combase.dll")]
    private static extern char* WindowsGetStringRawBuffer(nint text, out uint length);
}
