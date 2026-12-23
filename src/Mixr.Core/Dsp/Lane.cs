namespace Mixr.Core.Dsp;

/// <summary>
/// Carries one source to one output: a delay line that absorbs the difference between the two
/// devices' clocks. One capture thread calls <see cref="Write"/>, one render thread calls
/// <see cref="MixInto"/>.
/// </summary>
/// <remarks>
/// The amount buffered is the latency, so holding the fill at a target gives both the requested
/// delay and drift correction. The render side reads slightly faster or slower than real time to
/// steer the fill back to its target.
/// </remarks>
public sealed class Lane
{
    public const int SampleRate = 48_000;
    public const int Channels = 2;
    public const int MaxDelayMs = 2_000;

    /// <summary>Fill kept on top of the requested delay so 10 ms device bursts never run it dry.</summary>
    public const int SafetyMs = 30;

    private const int CapacityFrames = 1 << 17;
    private const int Mask = CapacityFrames - 1;
    private const int LookaheadFrames = 3;
    private const int FadeFrames = SampleRate / 200;
    private const int ResyncFrames = SampleRate * 80 / 1000;
    private const double CorrectionSeconds = 8;
    private const double MaxCorrection = 0.005;
    private const double FillSmoothingSeconds = 1;

    private readonly float[] _ring = new float[CapacityFrames * Channels];
    private long _written;
    private long _read;
    private int _targetFrames;
    private float _gain;

    private double _fraction;
    private double _smoothedFill;
    private float _appliedGain;
    private int _fadePosition;
    private int _appliedTarget;
    private bool _flowing;

    public Lane(int delayMs, float gain)
    {
        SetDelay(delayMs);
        Gain = gain;
        _appliedGain = gain;
    }

    public float Gain
    {
        get => Volatile.Read(ref _gain);
        set => Volatile.Write(ref _gain, value);
    }

    /// <summary>Current read speed relative to real time. 1 means the two clocks agree.</summary>
    public double Ratio { get; private set; } = 1;

    public double BufferedMs => (Volatile.Read(ref _written) - Volatile.Read(ref _read)) * 1000.0 / SampleRate;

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

        Volatile.Write(ref _written, written + frames);
    }

    /// <summary>Adds this lane's next samples to an interleaved stereo mix.</summary>
    public void MixInto(Span<float> mix)
    {
        var frames = mix.Length / Channels;
        var target = Volatile.Read(ref _targetFrames);
        var written = Volatile.Read(ref _written);
        var fill = written - _read;

        if (target != _appliedTarget)
        {
            _appliedTarget = target;
            _flowing = false;
        }

        if (!_flowing || fill > target + ResyncFrames)
        {
            if (fill < target)
            {
                return;
            }

            _flowing = true;
            _fadePosition = 0;
            _fraction = 0;
            _smoothedFill = target;
            Volatile.Write(ref _read, written - target);
            fill = target;
        }

        UpdateRatio(fill, target, frames);

        if (fill < (long)Math.Ceiling(frames * Ratio) + LookaheadFrames + 1)
        {
            _flowing = false;
            return;
        }

        Resample(mix, frames);
    }

    private void UpdateRatio(long fill, int target, int frames)
    {
        var weight = Math.Min(1, frames / (SampleRate * FillSmoothingSeconds));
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
                mix[(i * Channels) + channel] += level * Interpolate(read, (float)fraction, channel);
            }

            fraction += Ratio;
            var whole = (int)fraction;
            read += whole;
            fraction -= whole;
        }

        _fraction = fraction;
        Volatile.Write(ref _read, read);
    }

    /// <summary>Catmull-Rom interpolation between frame+1 and frame+2.</summary>
    private float Interpolate(long frame, float t, int channel)
    {
        var a = At(frame, channel);
        var b = At(frame + 1, channel);
        var c = At(frame + 2, channel);
        var d = At(frame + 3, channel);
        return b + (0.5f * t * (c - a + (t * ((2 * a) - (5 * b) + (4 * c) - d + (t * ((3 * (b - c)) + d - a))))));
    }

    private float At(long frame, int channel) => _ring[((int)(frame & Mask) * Channels) + channel];
}
