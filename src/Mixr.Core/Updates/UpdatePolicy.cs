namespace Mixr.Core.Updates;

/// <summary>When it is fine for the app to start setup on its own. "Install now" ignores this.</summary>
public static class UpdatePolicy
{
    /// <summary>How long no route may have carried sound, and how long after the start an installer left from an earlier run still goes in.</summary>
    public static readonly TimeSpan Quiet = TimeSpan.FromMinutes(2);

    /// <param name="silentFor">Time since a route last carried sound, counted from the start of the app when none has.</param>
    /// <param name="runningFor">Time since the app started.</param>
    /// <param name="installerLeftOver">The installer was already on disk when the app found it, so a person signing in is not listening yet. A microphone route is never silent, and this lets it update.</param>
    public static bool ShouldInstall(UpdateState update, bool windowOpen, TimeSpan silentFor, TimeSpan runningFor, bool installerLeftOver) =>
        update.Phase == UpdatePhase.Ready
        && !windowOpen
        && (silentFor >= Quiet || (installerLeftOver && runningFor < Quiet));
}
