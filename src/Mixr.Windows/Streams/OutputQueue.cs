using System.Diagnostics;
using Mixr.Core.Dsp;
using NAudio.CoreAudioApi;

namespace Mixr.Windows.Streams;

/// <summary>
/// Follows how much sound an output holds, by the clock of the output. That amount moves by up to 10 ms over
/// several minutes, because Windows asks for more on its own clock and the device plays on another.
/// </summary>
internal sealed class OutputQueue(AudioClockClient clock)
{
    private const double UsualMs = 62;
    private const double HeadroomMs = 10;
    private const double MostBelowMs = 30;
    private const double MostAboveMs = 0;
    private const int BlocksToWait = 100;

    private readonly double _ticksPerMs = clock.Frequency / 1000.0;
    private long _sent;
    private double _usualMs;
    private int _blocks;

    /// <summary>When the next frame sent will be heard, on the time line of <see cref="Stopwatch"/>. 0 while unknown.</summary>
    public double HeardAtMs { get; private set; }

    public void Sent(int frames)
    {
        _sent += frames;
        HeardAtMs = clock.GetPosition(out var played, out var at) && played > 0
            ? (at / 10_000.0) + (_sent * 1000.0 / Lane.SampleRate) - (played / _ticksPerMs)
            : 0;
    }

    /// <summary>How many frames less than usual the output holds now. Null until its clock runs.</summary>
    public int? ShortBy()
    {
        Sent(0);
        if (HeardAtMs == 0)
        {
            // Some drivers may never report a position. Their delay then follows the fill alone.
            return ++_blocks > BlocksToWait ? 0 : null;
        }

        var held = HeardAtMs - (Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency);
        if (_usualMs == 0)
        {
            // Outputs that share one amount are heard together. Only an output that holds more, such as Bluetooth, gets its own.
            _usualMs = held <= UsualMs ? UsualMs : held + HeadroomMs;
        }

        return (int)(Math.Clamp(_usualMs - held, -MostAboveMs, MostBelowMs) * Lane.SampleRate / 1000);
    }
}
