namespace Mixr.Core.Dsp;

/// <summary>
/// Carries one source to one output: a delay line that absorbs the difference between the two
/// devices' clocks. One capture thread calls <see cref="Write"/>, one render thread calls
/// <see cref="MixInto"/>.
/// </summary>
/// <remarks>
/// Audio arrives in packets of about 10 ms. The fill also counts the part of the next packet that has
/// passed since the last one. Without that, the delay would jump by a packet whenever the two devices'
/// clocks slide past each other.
/// </remarks>
public sealed class Lane
{
    public const int SampleRate = 48_000;
    public const int Channels = 2;
    public const int MaxDelayMs = 2_000;

    /// <summary>Fill kept on top of the requested delay so 10 ms device bursts never run it dry.</summary>
    public const int SafetyMs = 25;

    private const int CapacityFrames = 1 << 17;
    private const int Mask = CapacityFrames - 1;
    private const int LookaheadFrames = 3;
    private const int FadeFrames = SampleRate / 200;
    private const int UsualBlockFrames = SampleRate / 100;
    private const int BlocksToJudge = 20;
    private const double MaxPacketSeconds = 0.02;
    private const int ResyncFrames = SampleRate * 80 / 1000;
    private const double CorrectionSeconds = 8;
    private const double MaxCorrection = 0.005;
    private const double SmoothingSeconds = 1;

    private readonly float[] _ring = new float[CapacityFrames * Channels];
    private readonly TimeProvider _clock;
    private long _written;
    private long _writtenAt;
    private long _read;
    private int _targetFrames;
    private float _gain;

    private double _fraction;
    private double _smoothedFill;
    private float _appliedGain;
    private int _fadePosition;
    private int _appliedTarget;
    private long _continuousFrom;
    private int _room;
    private int _smallestBlock = int.MaxValue;
    private int _blocksSeen;
    private volatile bool _flowing;

    public Lane(int delayMs, float gain, TimeProvider? clock = null)
    {
        _clock = clock ?? TimeProvider.System;
        SetDelay(delayMs);
        Gain = gain;
        _appliedGain = gain;
    }

    public float Gain
    {
        get => Volatile.Read(ref _gain);
        set => Volatile.Write(ref _gain, value);
    }

    public double Ratio { get; private set; } = 1;

    /// <summary>Whether it has filled up to its delay and hands out sound.</summary>
    public bool IsFlowing => _flowing;

    /// <summary>How often the lane ran empty. Normal when a source stops, a dropout when it does not.</summary>
    public int TimesEmpty { get; private set; }

    public double BufferedMs => (Volatile.Read(ref _written) - Volatile.Read(ref _read)) * 1000.0 / SampleRate;

    /// <summary>
    /// Time between capturing a sound and hearing it from the output, averaged over about a second. 0 before anything played.
    /// </summary>
    public double LatencyMs { get; private set; }

    /// <summary>Tells the lane when the frame it hands out next will be heard, on the clock's time line.</summary>
    public void MeasureLatency(double heardAtMs, int frames)
    {
        if (!_flowing || heardAtMs == 0)
        {
            return;
        }

        var unread = Volatile.Read(ref _written) - _read - _fraction;
        var capturedAtMs = (Volatile.Read(ref _writtenAt) * 1000.0 / _clock.TimestampFrequency) - (unread * 1000 / SampleRate);
        var weight = LatencyMs == 0 ? 1 : Math.Min(1, frames / (SampleRate * SmoothingSeconds));
        LatencyMs += (heardAtMs - capturedAtMs - LatencyMs) * weight;
    }

    public void SetDelay(int delayMs)
    {
        var clamped = Math.Clamp(delayMs, 0, MaxDelayMs);
        Volatile.Write(ref _targetFrames, (clamped + SafetyMs) * SampleRate / 1000);
    }

    public void Write(ReadOnlySpan<float> samples)
    {
        var written = _written;
        var frames = samples.Length / Channels;
        var free = CapacityFrames - (int)(written - Volatile.Read(ref _read));
        frames = Math.Min(frames, free);

        var start = (int)(written & Mask) * Channels;
        var count = frames * Channels;
        var first = Math.Min(count, _ring.Length - start);
        samples[..first].CopyTo(_ring.AsSpan(start));
        samples[first..count].CopyTo(_ring);

        Volatile.Write(ref _writtenAt, _clock.GetTimestamp());
        Volatile.Write(ref _written, written + frames);
    }

    /// <summary>Adds this lane's next samples to an interleaved stereo mix.</summary>
    /// <param name="outputShortBy">
    /// Frames the output holds less than it usually does. The lane then holds more, so the sound is heard at the same time.
    /// </param>
    public void MixInto(Span<float> mix, int outputShortBy = 0)
    {
        var frames = mix.Length / Channels;
        var target = Volatile.Read(ref _targetFrames) + RoomForBlocks(frames);
        var written = Volatile.Read(ref _written);
        var arrived = written + FramesSinceLastPacket() - outputShortBy;
        var fill = arrived - _read;
        var moved = target != _appliedTarget;
        _appliedTarget = target;

        if (_flowing && (moved || fill > target + ResyncFrames) && arrived - target >= _continuousFrom)
        {
            // The ring still holds what was already played, so a longer delay repeats a little instead of going quiet.
            // It never goes back past a pause, or the end of the last song would play again.
            FadeOut(mix, frames, written - _read);
            StartAt(arrived - target, target);
            fill = target;
        }
        else if (!_flowing || moved)
        {
            _flowing = fill >= target;
            if (!_flowing)
            {
                return;
            }

            _continuousFrom = arrived - target;
            StartAt(arrived - target, target);
            fill = target;
        }

        UpdateRatio(fill, target, frames);

        if (written - _read < (long)Math.Ceiling(frames * Ratio) + LookaheadFrames + 1)
        {
            // Left in the ring, these last frames would open the next sound.
            FadeOut(mix, frames, written - _read);
            Volatile.Write(ref _read, written);
            _flowing = false;
            TimesEmpty++;
            return;
        }

        Resample(mix, frames);
    }

    private long FramesSinceLastPacket() =>
        (long)(Math.Min(_clock.GetElapsedTime(Volatile.Read(ref _writtenAt)).TotalSeconds, MaxPacketSeconds) * SampleRate);

    /// <summary>
    /// Extra fill for a device that always asks for more than the safety margin covers. It goes by the smallest of
    /// recent blocks, because one late block must not move the delay.
    /// </summary>
    private int RoomForBlocks(int frames)
    {
        _smallestBlock = Math.Min(_smallestBlock, frames);
        if (++_blocksSeen == BlocksToJudge)
        {
            _room = _smallestBlock > 2 * UsualBlockFrames ? _smallestBlock - UsualBlockFrames : 0;
            _smallestBlock = int.MaxValue;
            _blocksSeen = 0;
        }

        return _room;
    }

    private void StartAt(long read, int fill)
    {
        _flowing = true;
        _fadePosition = 0;
        _fraction = 0;
        _smoothedFill = fill;
        Volatile.Write(ref _read, read);
    }

    private void FadeOut(Span<float> mix, int frames, long available)
    {
        var length = (int)Math.Min(Math.Min(frames, FadeFrames), available - LookaheadFrames - 1);
        for (var i = 0; i < length; i++)
        {
            var level = _appliedGain * (1 - ((float)i / length));
            for (var channel = 0; channel < Channels; channel++)
            {
                mix[(i * Channels) + channel] += level * CatmullRom(_read + i, (float)_fraction, channel);
            }
        }
    }

    private void UpdateRatio(long fill, int target, int frames)
    {
        var weight = Math.Min(1, frames / (SampleRate * SmoothingSeconds));
        _smoothedFill += (fill - _smoothedFill) * weight;
        var correction = (_smoothedFill - target) / (SampleRate * CorrectionSeconds);
        Ratio = 1 + Math.Clamp(correction, -MaxCorrection, MaxCorrection);
    }

    private void Resample(Span<float> mix, int frames)
    {
        var read = _read;
        var fraction = _fraction;
        var gainStep = (Gain - _appliedGain) / frames;

        for (var i = 0; i < frames; i++)
        {
            _appliedGain += gainStep;
            var level = _appliedGain;
            if (_fadePosition < FadeFrames)
            {
                level *= (float)_fadePosition++ / FadeFrames;
            }

            for (var channel = 0; channel < Channels; channel++)
            {
                mix[(i * Channels) + channel] += level * CatmullRom(read, (float)fraction, channel);
            }

            fraction += Ratio;
            var whole = (int)fraction;
            read += whole;
            fraction -= whole;
        }

        _fraction = fraction;
        Volatile.Write(ref _read, read);
    }

    private float CatmullRom(long frame, float t, int channel)
    {
        var a = At(frame, channel);
        var b = At(frame + 1, channel);
        var c = At(frame + 2, channel);
        var d = At(frame + 3, channel);
        return b + (0.5f * t * (c - a + (t * ((2 * a) - (5 * b) + (4 * c) - d + (t * ((3 * (b - c)) + d - a))))));
    }

    private float At(long frame, int channel) => _ring[((int)(frame & Mask) * Channels) + channel];
}
