using Mixr.Core.Dsp;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Mixr.Windows.Streams;

internal sealed class RenderStream(string deviceId) : AudioThread($"output {deviceId}")
{
    private const long MinimumBuffer = 30 * 10_000;
    private const int PeriodsToHold = 2;

    private volatile Lane[] _lanes = [];

    public IReadOnlyList<Lane> Lanes
    {
        get => _lanes;
        set => _lanes = [.. value];
    }

    protected override unsafe void Pump(nint wakeHandle, Func<bool> waitForAudio)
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
        var hold = Math.Min(client.BufferSize, (int)(PeriodsToHold * client.DefaultDevicePeriod * Lane.SampleRate / TimeSpan.TicksPerSecond));
        var queue = new OutputQueue(client.AudioClockClient);
        Fill(render, hold, null);
        queue.Sent(hold);
        client.Start();

        while (waitForAudio())
        {
            var free = hold - client.CurrentPadding;
            if (free > 0)
            {
                Fill(render, free, queue.ShortBy());
                queue.Sent(free);
                MeasureLatency(queue.HeardAtMs, free);
            }
        }

        client.Stop();
    }

    private void MeasureLatency(double heardAtMs, int frames)
    {
        foreach (var lane in _lanes)
        {
            lane.MeasureLatency(heardAtMs, frames);
        }
    }

    /// <param name="shortBy">Null while the clock of the output has not started. The lanes wait for it.</param>
    private unsafe void Fill(AudioRenderClient render, int frames, int? shortBy)
    {
        var mix = new Span<float>((void*)render.GetBuffer(frames), frames * Lane.Channels);
        mix.Clear();
        if (shortBy is { } missing)
        {
            foreach (var lane in _lanes)
            {
                lane.MixInto(mix, missing);
            }
        }

        Limiter.Apply(mix);
        render.ReleaseBuffer(frames, AudioClientBufferFlags.None);
    }
}
