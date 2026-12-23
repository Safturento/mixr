namespace Mixr.Windows;

/// <summary>Lets one process at a time move apps. Windows frees the lock when that process ends.</summary>
public sealed class EngineLock : IDisposable
{
    private static readonly TimeSpan RetryInterval = TimeSpan.FromMilliseconds(100);

    private readonly FileStream _file;

    private EngineLock(FileStream file) => _file = file;

    /// <param name="patience">How long to keep trying. A guard holds the lock for a moment each second.</param>
    /// <returns>Null while another process holds the lock.</returns>
    public static EngineLock? TryTake(TimeSpan patience = default)
    {
        Directory.CreateDirectory(AppFolder.Path);
        var giveUpAt = DateTime.UtcNow + patience;
        while (true)
        {
            try
            {
                return new(new FileStream(Path.Combine(AppFolder.Path, "engine.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None));
            }
            catch (IOException) when (DateTime.UtcNow < giveUpAt)
            {
                Thread.Sleep(RetryInterval);
            }
            catch (IOException)
            {
                return null;
            }
        }
    }

    public void Dispose() => _file.Dispose();
}
