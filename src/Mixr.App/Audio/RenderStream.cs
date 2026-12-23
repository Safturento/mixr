using Mixr.Core.Dsp;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Mixr.App.Audio;

/// <summary>Mixes its lanes into one output device. Always shared mode, so other apps keep working.</summary>
internal sealed class RenderStream(string deviceId) : AudioThread($"output {deviceId}")
{
    private const long MinimumBuffer = 30 * 10_000;

    private volatile Lane[] _lanes = [];

    /// <summary>The lanes mixed into this output. Safe to replace while running.</summary>
    public IReadOnlyList<Lane> Lanes
    {
        get => _lanes;
        set => _lanes = [.. value];
    }

    protected override unsafe void Pump(IntPtr wakeHandle, Func<bool> waitForAudio)
    {
        using var devices = new MMDeviceEnumerator();
        using var client = devices.GetDevice(deviceId).CreateAudioClient();
        var format = WaveFormat.CreateIeeeFloatWaveFormat(Lane.SampleRate, Lane.Channels);
        var buffer = Math.Max(MinimumBuffer, 3 * client.DefaultDevicePeriod);
        client.Initialize(
            AudioClientShareMode.Shared,
            AudioClientStreamFlags.EventCallback | AudioClientStreamFlags.AutoConvertPcm | AudioClientStreamFlags.SrcDefaultQuality,
            buffer,
            0,
            format,
            Guid.Empty);
        client.SetEventHandle(wakeHandle);
        var render = client.AudioRenderClient;
        var capacity = client.BufferSize;
        Fill(render, capacity);
        client.Start();

        while (waitForAudio())
        {
            var free = capacity - client.CurrentPadding;
            if (free > 0)
            {
                Fill(render, free);
            }
        }

        client.Stop();
    }

    private unsafe void Fill(AudioRenderClient render, int frames)
    {
        var mix = new Span<float>((void*)render.GetBuffer(frames), frames * Lane.Channels);
        mix.Clear();
        foreach (var lane in _lanes)
        {
            lane.MixInto(mix);
        }

        ReportPeak(Limiter.Apply(mix));
        render.ReleaseBuffer(frames, AudioClientBufferFlags.None);
    }
}
