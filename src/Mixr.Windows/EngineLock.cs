using System.Security.Cryptography;
using System.Text;

namespace Mixr.Windows;

/// <summary>Lets one process at a time move apps for a given config folder.</summary>
public sealed class EngineLock : IDisposable
{
    private readonly FileStream _file;

    private EngineLock(FileStream file) => _file = file;

    /// <summary>A name for other system-wide objects tied to the same folder.</summary>
    public static string NameFor(string folder, string purpose) =>
        $@"Local\mixr-{purpose}-{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(folder.ToLowerInvariant())))[..16]}";

    /// <summary>Returns null while another process holds the lock. Windows frees it when that process ends.</summary>
    public static EngineLock? TryTake(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            return new(new FileStream(Path.Combine(folder, "engine.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None));
        }
        catch (IOException)
        {
            return null;
        }
    }

    public void Dispose() => _file.Dispose();
}
