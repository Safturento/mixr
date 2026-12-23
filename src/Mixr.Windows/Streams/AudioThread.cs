using System.Runtime.InteropServices;

namespace Mixr.Windows.Streams;

/// <summary>
/// Runs one WASAPI stream on its own high-priority thread. A stream never restarts itself: it runs
/// until stopped, or until Windows takes the device away, and then <see cref="Error"/> says why.
/// </summary>
internal abstract class AudioThread : IDisposable
{
    private static readonly TimeSpan OpenTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(2);

    private readonly Thread _thread;
    private readonly AutoResetEvent _wake = new(false);
    private readonly ManualResetEventSlim _opened = new(false);
    private volatile bool _stopping;

    protected AudioThread(string name)
    {
        _thread = new Thread(Run) { IsBackground = true, Name = name };
    }

    /// <summary>Raised on the audio thread when the stream ends by itself.</summary>
    public event Action? Failed;

    /// <summary>The HRESULT that ended the stream, or null while it is healthy.</summary>
    public int? Error { get; private set; }

    /// <summary>Starts the stream and waits until audio flows. Returns false when the device refused.</summary>
    public bool Open()
    {
        _thread.Start();
        if (!_opened.Wait(OpenTimeout))
        {
            Error ??= Hresults.Timeout;
        }

        return Error is null;
    }

    public void Dispose()
    {
        _stopping = true;
        _wake.Set();
        // A thread still stuck in opening ends by itself once Windows answers.
        if (_thread.IsAlive && _opened.IsSet)
        {
            _thread.Join(StopTimeout);
        }

        GC.SuppressFinalize(this);
    }

    /// <summary>Opens the device, then moves audio each time <paramref name="waitForAudio"/> returns true.</summary>
    protected abstract void Pump(nint wakeHandle, Func<bool> waitForAudio);

    private void Run()
    {
        var taskIndex = 0u;
        var priority = AvSetMmThreadCharacteristicsW("Pro Audio", ref taskIndex);
        try
        {
            Pump(_wake.SafeWaitHandle.DangerousGetHandle(), WaitForAudio);
        }
        catch (Exception e)
        {
            // Every failure here is Windows refusing or removing a device. The engine reads the code and replans.
            Error = _stopping ? null : e.HResult;
        }
        finally
        {
            _opened.Set();
            if (priority != 0)
            {
                AvRevertMmThreadCharacteristics(priority);
            }
        }

        if (Error is not null)
        {
            Failed?.Invoke();
        }
    }

    private bool WaitForAudio()
    {
        _opened.Set();
        _wake.WaitOne(200);
        return !_stopping;
    }

    [DllImport("avrt.dll", CharSet = CharSet.Unicode)]
    private static extern nint AvSetMmThreadCharacteristicsW(string task, ref uint index);

    [DllImport("avrt.dll")]
    private static extern bool AvRevertMmThreadCharacteristics(nint handle);
}
