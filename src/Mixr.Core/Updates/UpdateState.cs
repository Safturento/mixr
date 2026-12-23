namespace Mixr.Core.Updates;

public enum UpdatePhase
{
    /// <summary>Version 0.0.0, which never checks.</summary>
    Development,
    Current,
    CouldNotCheck,

    /// <summary>A newer version exists and is being fetched.</summary>
    Downloading,

    /// <summary>The installer is on disk and its hash is right.</summary>
    Ready,

    /// <summary>Setup is running and is about to ask mixr to quit.</summary>
    Installing,

    /// <summary>Setup was started for this version and the app is still older.</summary>
    DidNotInstall,
}

/// <summary>What the window says about updates.</summary>
/// <param name="Available">The newer version for Downloading, Ready, Installing and DidNotInstall. Null otherwise.</param>
public sealed record UpdateState(UpdatePhase Phase, Version Running, Version? Available = null)
{
    public static readonly Version DevelopmentVersion = new(0, 0, 0);

    /// <summary>The window can offer to install now.</summary>
    public bool CanInstall => Phase is UpdatePhase.Ready or UpdatePhase.DidNotInstall;

    /// <param name="tried">The version setup was last started for, or null.</param>
    /// <param name="offer">The newest release found, or null when none is newer or none was found yet.</param>
    /// <param name="offerReady">The installer for <paramref name="offer"/> is on disk and its hash is right.</param>
    /// <param name="checkFailed">The last check or download failed.</param>
    public static UpdateState Resolve(Version running, Version? tried, Version? offer, bool offerReady, bool checkFailed)
    {
        if (running == DevelopmentVersion)
        {
            return new(UpdatePhase.Development, running);
        }

        var newer = offer > running ? offer : null;
        if (newer is not null && offerReady && newer != tried)
        {
            return new(UpdatePhase.Ready, running, newer);
        }

        if (tried > running && (newer is null || newer <= tried))
        {
            return new(UpdatePhase.DidNotInstall, running, tried);
        }

        if (checkFailed)
        {
            return new(UpdatePhase.CouldNotCheck, running);
        }

        return newer is null ? new(UpdatePhase.Current, running) : new(UpdatePhase.Downloading, running, newer);
    }
}
