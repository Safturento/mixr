namespace Mixr.Core.Dsp;

/// <summary>Leaves normal levels untouched and rounds off peaks, so summed sources never clip hard.</summary>
public static class Limiter
{
    private const float Knee = 0.9f;

    public static void Apply(Span<float> samples)
    {
        foreach (ref var sample in samples)
        {
            var magnitude = Math.Abs(sample);
            if (magnitude > Knee)
            {
                var over = (magnitude - Knee) / (1 - Knee);
                sample = MathF.CopySign(Knee + ((1 - Knee) * MathF.Tanh(over)), sample);
            }
        }
    }
}
