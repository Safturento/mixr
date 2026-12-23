namespace Mixr.Core.Routing;

/// <summary>
/// How soon a copy can be heard, in milliseconds. A copy of an app or a device is compared with hearing that directly,
/// a microphone with the moment of recording.
/// </summary>
/// <remarks>
/// Measured on Windows 11 with a Focusrite and a VoiceMeeter device. Both only work in blocks of 10 ms. Windows hands
/// over the sound of one app about 40 ms later than the sound of a whole device.
/// </remarks>
public static class Timing
{
    public const int App = 80;
    public const int Playback = 45;
    public const int Input = 90;

    public static int Earliest(SourceKind source) => source switch
    {
        SourceKind.App => App,
        SourceKind.Playback => Playback,
        _ => Input,
    };
}
