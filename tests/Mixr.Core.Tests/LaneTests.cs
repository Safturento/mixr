using Mixr.Core.Dsp;

namespace Mixr.Core.Tests;

public class LaneTests
{
    private const int Block = 480;

    [Theory]
    [InlineData(0)]
    [InlineData(150)]
    public void An_impulse_arrives_after_the_requested_delay(int delayMs)
    {
        var lane = new Lane(delayMs, 1);
        var output = Run(lane, seconds: 2, input: frame => frame == 24_000 ? 1f : 0f);

        var peak = Array.IndexOf(output, output.Max());

        var expected = 24_000 + ((delayMs + Lane.SafetyMs) * 48);
        Assert.InRange(peak, expected - Block - 2, expected);
    }

    [Theory]
    [InlineData(1.0005)]
    [InlineData(0.9995)]
    public void Delay_stays_put_when_the_two_clocks_disagree(double writerSpeed)
    {
        var lane = new Lane(150, 1);
        var mix = new float[Block * 2];
        var owed = 0.0;
        var gaps = 0;

        for (var block = 0; block < 100 * 60 * 10; block++)
        {
            owed += Block * writerSpeed;
            var frames = (int)owed;
            owed -= frames;
            lane.Write(Constant(frames, 0.5f));

            Array.Clear(mix);
            lane.MixInto(mix);
            if (block > 100 && mix.Any(s => s < 0.49f))
            {
                gaps++;
            }
        }

        Assert.Equal(0, gaps);
        Assert.InRange(lane.BufferedMs, 160, 190);
    }

    [Fact]
    public void A_tone_survives_resampling_without_audible_distortion()
    {
        var lane = new Lane(0, 1);
        static float Tone(double frame) => (float)(0.5 * Math.Sin(2 * Math.PI * 1000 * frame / 48_000));

        var output = Run(lane, seconds: 3, Tone, writerSpeed: 1.0005);

        var settled = output[96_000..];
        var worstStep = settled.Zip(settled.Skip(1), (a, b) => Math.Abs(b - a)).Max();
        var steepestStepOfTheTone = 0.5 * 2 * Math.PI * 1000 / 48_000;
        Assert.InRange(settled.Max(), 0.49f, 0.51f);
        Assert.InRange(worstStep, 0, steepestStepOfTheTone * 1.02);
    }

    [Fact]
    public void Resumes_at_the_same_delay_after_the_source_goes_quiet()
    {
        var lane = new Lane(100, 1);
        var mix = new float[Block * 2];
        for (var i = 0; i < 100; i++)
        {
            lane.Write(Constant(Block, 0.5f));
            lane.MixInto(mix);
        }

        for (var i = 0; i < 100; i++)
        {
            lane.MixInto(mix);
        }

        var blocksUntilSound = 0;
        do
        {
            lane.Write(Constant(Block, 0.5f));
            Array.Clear(mix);
            lane.MixInto(mix);
            blocksUntilSound++;
        }
        while (mix.Max() < 0.4f && blocksUntilSound < 50);

        Assert.InRange(blocksUntilSound * 10, 100, 100 + Lane.SafetyMs + 10);
    }

    [Fact]
    public void Delay_does_not_move_when_packets_slide_past_the_output()
    {
        var clock = new ManualClock();
        var lane = new Lane(0, 1, clock);
        var mix = new float[Block * 2];
        var delays = new List<double>();
        double nextPacket = 3;
        long sent = 0;
        for (var block = 0; block < 100 * 400; block++)
        {
            var now = block * 10.0;
            while (nextPacket <= now)
            {
                clock.Milliseconds = nextPacket;
                var packet = new float[Block * 2];
                for (var i = 0; i < Block; i++, sent++)
                {
                    packet[2 * i] = packet[(2 * i) + 1] = (float)(sent * (10 / 1.0001) / Block / 100_000);
                }

                lane.Write(packet);
                nextPacket += 10 / 1.0001;
            }

            clock.Milliseconds = now;
            Array.Clear(mix);
            lane.MixInto(mix);
            if (block > 100 * 60)
            {
                delays.Add(now - (mix[0] * 100_000.0));
            }
        }

        Assert.InRange(delays.Max() - delays.Min(), 0, 1.5);
    }

    [Fact]
    public void Sound_is_heard_at_a_steady_time_when_the_output_holds_more_or_less()
    {
        var clock = new ManualClock();
        var lane = new Lane(0, 1, clock);
        var mix = new float[Block * 2];
        var heardAfter = new List<double>();
        for (var block = 0; block < 100 * 300; block++)
        {
            clock.Milliseconds = block * 10;
            lane.Write(Constant(Block, block / 100_000f));
            var shortByMs = 10.0 * (block % 10_000) / 10_000;
            Array.Clear(mix);
            lane.MixInto(mix, (int)(shortByMs * Lane.SampleRate / 1000));
            if (block > 100 * 60 && block % 10_000 > 3_000)
            {
                heardAfter.Add(lane.BufferedMs - shortByMs);
            }
        }

        Assert.InRange(heardAfter.Max() - heardAfter.Min(), 0, 1.5);
    }

    [Theory]
    [InlineData(1_440)]
    [InlineData(1_920)]
    public void Plays_on_a_device_that_asks_for_large_blocks(int block)
    {
        var lane = new Lane(0, 1);
        var mix = new float[block * 2];
        var gaps = 0;
        for (var i = 0; i < 200; i++)
        {
            for (var written = 0; written < block; written += Block)
            {
                lane.Write(Constant(Math.Min(Block, block - written), 0.5f));
            }

            Array.Clear(mix);
            lane.MixInto(mix);
            gaps += i > 30 && mix.Any(s => s < 0.49f) ? 1 : 0;
        }

        Assert.Equal(0, gaps);
    }

    [Fact]
    public void A_burst_of_late_blocks_does_not_move_the_delay()
    {
        var lane = new Lane(100, 1);
        var steady = 0.0;
        for (var i = 0; i < 400; i++)
        {
            var late = i is >= 200 and < 210;
            lane.Write(Constant(late ? 2 * Block : Block, 0.5f));
            lane.MixInto(new float[(late ? 2 * Block : Block) * 2]);
            steady = i == 199 ? lane.BufferedMs : steady;
        }

        Assert.InRange(lane.BufferedMs, steady - 1, steady + 1);
    }

    [Fact]
    public void A_longer_delay_does_not_replay_sound_from_before_a_pause()
    {
        var lane = new Lane(0, 1);
        var mix = new float[Block * 2];
        void Play(int blocks, float value, bool silent = false)
        {
            for (var i = 0; i < blocks; i++)
            {
                if (!silent)
                {
                    lane.Write(Constant(Block, value));
                }

                Array.Clear(mix);
                lane.MixInto(mix);
                Assert.True(value < 0 || mix.All(s => s >= 0), "Sound from before the pause came back.");
            }
        }

        Play(300, -0.5f);
        Play(20, -0.5f, silent: true);
        Play(30, 0.5f);
        lane.SetDelay(1000);
        Play(200, 0.5f);
        Assert.InRange(mix[0], 0.49f, 0.51f);
    }

    [Theory]
    [InlineData(150, 155)]
    [InlineData(155, 150)]
    [InlineData(0, 400)]
    public void Changing_the_delay_leaves_no_gap(int before, int after)
    {
        var lane = new Lane(before, 1);
        var mix = new float[Block * 2];
        var silent = 0;
        for (var i = 0; i < 200; i++)
        {
            if (i == 100)
            {
                lane.SetDelay(after);
            }

            lane.Write(Constant(Block, 0.5f));
            Array.Clear(mix);
            lane.MixInto(mix);
            silent += i >= 100 ? mix.Count(s => s < 0.24f) / 2 : 0;
        }

        Assert.Equal(0, silent);
        Assert.InRange(lane.BufferedMs, after + Lane.SafetyMs - 11, after + Lane.SafetyMs + 1);
    }

    [Fact]
    public void Limiter_keeps_quiet_sound_untouched_and_loud_sound_below_full_scale()
    {
        float[] samples = [0.5f, -0.5f, 3f, -3f];

        Limiter.Apply(samples);

        Assert.Equal(0.5f, samples[0]);
        Assert.Equal(-0.5f, samples[1]);
        Assert.InRange(samples[2], 0.9f, 1f);
        Assert.InRange(samples[3], -1f, -0.9f);
    }

    private static float[] Run(Lane lane, int seconds, Func<double, float> input, double writerSpeed = 1)
    {
        var output = new List<float>();
        var mix = new float[Block * 2];
        var owed = 0.0;
        long written = 0;
        for (var block = 0; block < seconds * 100; block++)
        {
            owed += Block * writerSpeed;
            var frames = (int)owed;
            owed -= frames;
            var samples = new float[frames * 2];
            for (var i = 0; i < frames; i++, written++)
            {
                samples[2 * i] = samples[(2 * i) + 1] = input(written);
            }

            lane.Write(samples);
            Array.Clear(mix);
            lane.MixInto(mix);
            output.AddRange(mix.Where((_, i) => i % 2 == 0));
        }

        return [.. output];
    }

    private sealed class ManualClock : TimeProvider
    {
        public double Milliseconds { get; set; }

        public override long TimestampFrequency => 1_000_000;

        public override long GetTimestamp() => (long)(Milliseconds * 1000);
    }

    private static float[] Constant(int frames, float value)
    {
        var samples = new float[frames * 2];
        Array.Fill(samples, value);
        return samples;
    }
}
