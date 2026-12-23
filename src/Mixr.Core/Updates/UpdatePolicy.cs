namespace Mixr.Core.Updates;

/// <summary>When it is fine for the app to start setup on its own. "Install now" ignores this.</summary>
public static class UpdatePolicy
{
    /// <summary>How long no route may have carried sound.</summary>
    public static readonly TimeSpan Quiet = TimeSpan.FromMinutes(2);

    /// <param name="silentFor">Time since a route last carried sound, counted from the start of the app when none has.</param>
    public static bool ShouldInstall(UpdateState update, bool windowOpen, TimeSpan silentFor) =>
        update.Phase == UpdatePhase.Ready && !windowOpen && silentFor >= Quiet;
}
