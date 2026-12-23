using System.Runtime.InteropServices;

namespace Mixr.Windows.Streams;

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

    public event Action? Failed;

    public int? Error { get; private set; }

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
        if (_thread.IsAlive && _opened.IsSet)
        {
            _thread.Join(StopTimeout);
        }

        GC.SuppressFinalize(this);
    }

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
            Error = _stopping ? null : e.HResult;
            Log.Write($"{Thread.CurrentThread.Name} ended: {e.GetType().Name} {e.Message}");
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
