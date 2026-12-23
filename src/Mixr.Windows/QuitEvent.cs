namespace Mixr.Windows;

/// <summary>
/// Setup sets this event while it replaces the program files. While it is set no mixr process may run: each one
/// leaves at once, and the one that is running quits as if the person had chosen Quit.
/// </summary>
public static class QuitEvent
{
    private const string Name = @"Local\mixr-quit";

    /// <summary>Creates the event when setup has not, so every process holds the same one.</summary>
    public static EventWaitHandle Open() => new(false, EventResetMode.ManualReset, Name);
}
