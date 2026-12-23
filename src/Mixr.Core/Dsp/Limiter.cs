namespace Mixr.Core.Dsp;

/// <summary>Leaves normal levels untouched and rounds off peaks, so summed sources never clip hard.</summary>
public static class Limiter
{
    private const float Knee = 0.9f;

    /// <summary>Limits in place and returns the loudest sample after limiting.</summary>
    public static float Apply(Span<float> samples)
    {
        var peak = 0f;
        foreach (ref var sample in samples)
        {
            var magnitude = Math.Abs(sample);
            if (magnitude > Knee)
            {
                var over = (magnitude - Knee) / (1 - Knee);
                magnitude = Knee + ((1 - Knee) * MathF.Tanh(over));
                sample = MathF.CopySign(magnitude, sample);
            }

            peak = Math.Max(peak, magnitude);
        }

        return peak;
    }
}
