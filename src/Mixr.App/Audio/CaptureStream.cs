using Mixr.Core.Dsp;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Mixr.App.Audio;

/// <summary>Reads one source (a microphone, one app, or everything an output plays) into its lanes.</summary>
internal sealed class CaptureStream : AudioThread
{
    private const long BufferDuration = 40 * 10_000;

    private readonly Func<AudioClient> _open;
    private readonly AudioClientStreamFlags _flags;
    private volatile Lane[] _lanes = [];

    private CaptureStream(string name, Func<AudioClient> open, AudioClientStreamFlags flags)
        : base(name)
    {
        _open = open;
        _flags = flags | AudioClientStreamFlags.EventCallback | AudioClientStreamFlags.AutoConvertPcm | AudioClientStreamFlags.SrcDefaultQuality;
    }

    /// <summary>The lanes this source feeds. Safe to replace while running.</summary>
    public IReadOnlyList<Lane> Lanes
    {
        get => _lanes;
        set => _lanes = [.. value];
    }

    public static CaptureStream Microphone(string deviceId) =>
        new($"mic {deviceId}", () => OpenDevice(deviceId), AudioClientStreamFlags.None);

    public static CaptureStream OutputLoopback(string deviceId) =>
        new($"loopback {deviceId}", () => OpenDevice(deviceId), AudioClientStreamFlags.Loopback);

    public static CaptureStream App(uint processId) =>
        new(
            $"app {processId}",
            () => AudioClient.ActivateProcessLoopbackAsync(processId, ProcessLoopbackMode.IncludeTargetProcessTree).GetAwaiter().GetResult(),
            AudioClientStreamFlags.Loopback);

    protected override unsafe void Pump(IntPtr wakeHandle, Func<bool> waitForAudio)
    {
        using var client = _open();
        var format = WaveFormat.CreateIeeeFloatWaveFormat(Lane.SampleRate, Lane.Channels);
        client.Initialize(AudioClientShareMode.Shared, _flags, BufferDuration, 0, format, Guid.Empty);
        client.SetEventHandle(wakeHandle);
        var capture = client.AudioCaptureClient;
        var silence = Array.Empty<float>();
        client.Start();

        while (waitForAudio())
        {
            while (capture.GetNextPacketSize() > 0)
            {
                var data = capture.GetBuffer(out var frames, out var flags);
                var count = frames * Lane.Channels;
                if (flags.HasFlag(AudioClientBufferFlags.Silent))
                {
                    if (silence.Length < count)
                    {
                        silence = new float[count];
                    }

                    Deliver(silence.AsSpan(0, count));
                }
                else
                {
                    Deliver(new ReadOnlySpan<float>((void*)data, count));
                }

                capture.ReleaseBuffer(frames);
            }
        }

        client.Stop();
    }

    private static AudioClient OpenDevice(string deviceId)
    {
        using var devices = new MMDeviceEnumerator();
        return devices.GetDevice(deviceId).CreateAudioClient();
    }

    private void Deliver(ReadOnlySpan<float> samples)
    {
        foreach (var lane in _lanes)
        {
            lane.Write(samples);
        }

        var peak = 0f;
        foreach (var sample in samples)
        {
            peak = Math.Max(peak, Math.Abs(sample));
        }

        ReportPeak(peak);
    }
}
