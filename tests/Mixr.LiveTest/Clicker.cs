using System.Diagnostics;
using Mixr.Core.Dsp;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Mixr.LiveTest;

/// <summary>
/// Stands in for Spotify: a separate process that plays a short click every second, far too quiet to hear.
/// A tone at a hundredth of that runs in between, so Windows reports the app as playing.
/// </summary>
internal static class Clicker
{
    /// <summary>-70 dBFS.</summary>
    public const float Loudness = 0.0003f;

    private const int BurstFrames = Lane.SampleRate / 50;

    /// <summary>Runs a copy of this program under another file name, because mixr knows apps by file name.</summary>
    public static Process Start(string exe) =>
        Process.Start(new ProcessStartInfo(exe, "click") { UseShellExecute = false, RedirectStandardInput = true })!;

    public static unsafe void Run()
    {
        using var client = AudioClient.ActivateDefaultDeviceAsync(DataFlow.Render).GetAwaiter().GetResult();
        var format = WaveFormat.CreateIeeeFloatWaveFormat(Lane.SampleRate, Lane.Channels);
        client.Initialize(
            AudioClientShareMode.Shared,
            AudioClientStreamFlags.EventCallback | AudioClientStreamFlags.AutoConvertPcm | AudioClientStreamFlags.SrcDefaultQuality,
            300_000,
            0,
            format,
            Guid.Empty);
        using var wake = new AutoResetEvent(false);
        client.SetEventHandle(wake.SafeWaitHandle.DangerousGetHandle());
        var render = client.AudioRenderClient;
        var capacity = client.BufferSize;
        long frame = 0;
        client.Start();

        // Ends when the test closes our input, also when the test itself is killed.
        var parent = Task.Run(() => Console.In.ReadToEnd());
        while (!parent.IsCompleted)
        {
            wake.WaitOne(100);
            var frames = capacity - client.CurrentPadding;
            if (frames <= 0)
            {
                continue;
            }

            var samples = new Span<float>((void*)render.GetBuffer(frames), frames * Lane.Channels);
            for (var i = 0; i < frames; i++, frame++)
            {
                var at = frame % Lane.SampleRate;
                var value = MathF.Sin(MathF.Tau * 1000 * at / Lane.SampleRate) * (at < BurstFrames ? Loudness : Loudness / 100);
                samples[2 * i] = samples[(2 * i) + 1] = value;
            }

            render.ReleaseBuffer(frames, AudioClientBufferFlags.None);
        }
    }
}
