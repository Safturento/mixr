using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Mixr.Windows;

/// <param name="App">File name in lower case, such as "spotify.exe".</param>
internal sealed record ProcessEntry(uint Id, uint Parent, string App);

/// <summary>One look at every running process.</summary>
internal sealed class Processes
{
    private const uint SnapshotProcesses = 2;
    private const uint QueryLimitedInformation = 0x1000;

    private readonly Dictionary<uint, ProcessEntry> _byId = [];

    private Processes()
    {
    }

    public static Processes Snapshot()
    {
        var result = new Processes();
        var handle = CreateToolhelp32Snapshot(SnapshotProcesses, 0);
        if (handle == -1)
        {
            return result;
        }

        var entry = new Entry { Size = (uint)Marshal.SizeOf<Entry>() };
        for (var more = Process32FirstW(handle, ref entry); more; more = Process32NextW(handle, ref entry))
        {
            result._byId[entry.Id] = new ProcessEntry(entry.Id, entry.Parent, entry.File.ToLowerInvariant());
        }

        CloseHandle(handle);
        return result;
    }

    public string? AppOf(uint id) => _byId.GetValueOrDefault(id)?.App;

    public bool IsRunning(Predicate<string> app) => _byId.Values.Any(p => app(p.App));

    public IEnumerable<uint> Running(string app) => _byId.Values.Where(p => p.App == app).Select(p => p.Id);

    /// <summary>The top process of each running copy of an app. Its process tree holds all of that copy's sound.</summary>
    public IEnumerable<uint> Roots(string app) =>
        _byId.Values.Where(p => p.App == app && AppOf(p.Parent) != app).Select(p => p.Id).Order();

    /// <summary>The app's own name from its file, such as "Google Chrome".</summary>
    public static string DisplayName(uint id, string app)
    {
        var fallback = Path.GetFileNameWithoutExtension(app);
        if (PathOf(id) is not { } path)
        {
            return fallback;
        }

        try
        {
            var description = FileVersionInfo.GetVersionInfo(path).FileDescription?.Trim();
            return string.IsNullOrEmpty(description) ? fallback : description;
        }
        catch (FileNotFoundException)
        {
            return fallback;
        }
    }

    /// <summary>The program file, or null when the process has ended.</summary>
    public static string? PathOf(uint id)
    {
        var process = OpenProcess(QueryLimitedInformation, false, id);
        if (process == 0)
        {
            return null;
        }

        var buffer = new char[1024];
        var length = (uint)buffer.Length;
        var found = QueryFullProcessImageNameW(process, 0, buffer, ref length);
        CloseHandle(process);
        return found ? new string(buffer, 0, (int)length) : null;
    }

    [DllImport("kernel32.dll")]
    private static extern nint CreateToolhelp32Snapshot(uint flags, uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Process32FirstW(nint snapshot, ref Entry entry);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Process32NextW(nint snapshot, ref Entry entry);

    [DllImport("kernel32.dll")]
    private static extern nint OpenProcess(uint access, bool inherit, uint id);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageNameW(nint process, uint flags, [Out] char[] path, ref uint length);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(nint handle);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Entry
    {
        public uint Size;
        public uint Usage;
        public uint Id;
        public nint Heap;
        public uint Module;
        public uint Threads;
        public uint Parent;
        public int Priority;
        public uint Flags;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string File;
    }
}
