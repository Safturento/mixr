using System.Runtime.InteropServices;

namespace Mixr.App.Audio;

/// <summary>
/// Runs one WASAPI stream on its own high-priority thread. A stream never restarts itself: it runs
/// until stopped or until Windows takes the device away, and then reports why through <see cref="Error"/>.
/// </summary>
internal abstract class AudioThread : IDisposable
{
    private readonly Thread _thread;
    private readonly AutoResetEvent _wake = new(false);
    private volatile bool _stopping;
    private float _peak;

    protected AudioThread(string name)
    {
        _thread = new Thread(Run) { IsBackground = true, Name = name };
    }

    /// <summary>Raised on the audio thread when the stream ends by itself.</summary>
    public event Action? Failed;

    /// <summary>The HRESULT that ended the stream, or null while it is healthy.</summary>
    public int? Error { get; private set; }

    public bool Running { get; private set; }

    public void Start() => _thread.Start();

    /// <summary>Returns the loudest sample since the last call.</summary>
    public float TakePeak() => Interlocked.Exchange(ref _peak, 0);

    public void Dispose()
    {
        _stopping = true;
        _wake.Set();
        if (_thread.IsAlive && Thread.CurrentThread != _thread)
        {
            _thread.Join();
        }

        _wake.Dispose();
        GC.SuppressFinalize(this);
    }

    /// <summary>Opens the device, then moves audio each time <paramref name="waitForAudio"/> returns true.</summary>
    protected abstract void Pump(IntPtr wakeHandle, Func<bool> waitForAudio);

    protected void ReportPeak(float peak)
    {
        if (peak > Volatile.Read(ref _peak))
        {
            Volatile.Write(ref _peak, peak);
        }
    }

    private void Run()
    {
        var taskIndex = 0u;
        var priority = AvSetMmThreadCharacteristicsW("Pro Audio", ref taskIndex);
        try
        {
            Pump(_wake.SafeWaitHandle.DangerousGetHandle(), WaitForAudio);
        }
        catch (Exception e) when (e is COMException or ExternalException or InvalidOperationException or ArgumentException or NotSupportedException)
        {
            Error = e.HResult;
        }
        finally
        {
            Running = false;
            if (priority != 0)
            {
                AvRevertMmThreadCharacteristics(priority);
            }
        }

        if (Error is not null && !_stopping)
        {
            Failed?.Invoke();
        }
    }

    private bool WaitForAudio()
    {
        Running = true;
        _wake.WaitOne(200);
        return !_stopping;
    }

    [DllImport("avrt.dll", CharSet = CharSet.Unicode)]
    private static extern nint AvSetMmThreadCharacteristicsW(string task, ref uint index);

    [DllImport("avrt.dll")]
    private static extern bool AvRevertMmThreadCharacteristics(nint handle);
}
