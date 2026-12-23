namespace Mixr.Windows;

internal static class Hresults
{
    /// <summary>AUDCLNT_E_DEVICE_IN_USE: another app opened the device in exclusive mode.</summary>
    public const int DeviceInUse = unchecked((int)0x8889000A);

    /// <summary>AUDCLNT_E_EXCLUSIVE_MODE_ONLY.</summary>
    public const int ExclusiveModeOnly = unchecked((int)0x88890012);

    /// <summary>ERROR_TIMEOUT as an HRESULT.</summary>
    public const int Timeout = unchecked((int)0x800705B4);

    public static bool IsHeld(int code) => code is DeviceInUse or ExclusiveModeOnly;
}
