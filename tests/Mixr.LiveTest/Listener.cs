using System.Diagnostics;
using Mixr.Core.Dsp;
using Mixr.Windows.Streams;

namespace Mixr.LiveTest;

/// <summary>Records what one process tree plays on any device, so other sound on the PC never gets in the way.</summary>
internal static class Listener
{
    /// <summary>Returns the start of each click in milliseconds.</summary>
    public static List<double> Clicks(int processId, TimeSpan duration)
    {
        var samples = Record(processId, duration);
        var clicks = new List<double>();
        var quietFrames = int.MaxValue / 2;
        for (var frame = 0; frame < samples.Count / 2; frame++)
        {
            if (Math.Abs(samples[2 * frame]) < Clicker.Loudness * 0.05f)
            {
                quietFrames++;
                continue;
            }

            if (quietFrames > Lane.SampleRate / 100)
            {
                clicks.Add(frame * 1000.0 / Lane.SampleRate);
            }

            quietFrames = 0;
        }

        return clicks;
    }

    public static float Peak(int processId, TimeSpan duration) => Record(processId, duration).Select(Math.Abs).DefaultIfEmpty().Max();

    private static List<float> Record(int processId, TimeSpan duration)
    {
        using var stream = CaptureStream.App((uint)processId);
        var lane = new Lane(0, 1);
        stream.Lanes = [lane];
        if (!stream.Open())
        {
            throw new InvalidOperationException($"Could not listen to process {processId}: 0x{stream.Error:X8}");
        }

        var samples = new List<float>();
        var block = new float[Lane.SampleRate / 100 * Lane.Channels];
        var clock = Stopwatch.StartNew();
        long blocks = 0;
        while (clock.Elapsed < duration)
        {
            while (blocks * 10 < clock.ElapsedMilliseconds)
            {
                Array.Clear(block);
                lane.MixInto(block);
                samples.AddRange(block);
                blocks++;
            }

            Thread.Sleep(2);
        }

        return samples;
    }
}
