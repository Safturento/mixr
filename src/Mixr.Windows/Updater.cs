using System.Diagnostics;
using System.Globalization;
using Mixr.Core.Updates;

namespace Mixr.Windows;

/// <summary>
/// Looks for a newer release, keeps its installer on disk and starts setup. Setup replaces the program files and
/// restarts mixr. Nothing here may stop routing or crash the app, so every failure ends in the log and a retry.
/// </summary>
public sealed class Updater : IDisposable
{
    public const string FeedVariable = "MIXR_UPDATE_FEED";
    public static readonly Uri DefaultFeed = new("https://github.com/Safturento/mixr/releases/latest/download/update.json");

    private static readonly TimeSpan CheckEvery = TimeSpan.FromHours(1);
    private static readonly TimeSpan RetrySoon = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan RetryLater = TimeSpan.FromMinutes(5);

    private readonly Lock _gate = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _checkNow = new(0);
    private readonly HttpClient _http = new();
    private readonly Version _running;
    private readonly string _logPath;
    private readonly string _triedPath;
    private readonly UpdateFeed _feed;
    private Version? _tried;
    private UpdateManifest? _offer;
    private bool _offerReady;
    private bool _checkFailed;
    private bool _installerLeftOver;
    private volatile UpdateState _state;

    /// <param name="running">The version of this build. 0.0.0 is a development build and never checks.</param>
    /// <param name="folder">The mixr folder in the user's local data. Installers go in <c>updates</c> below it.</param>
    public Updater(Version running, string folder, Uri? feed = null)
    {
        _running = UpdateManifest.Normalize(running);
        _logPath = Path.Combine(folder, "update.log");
        var updates = Path.Combine(folder, "updates");
        _triedPath = Path.Combine(updates, UpdateFeed.TriedName);
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("mixr");
        _feed = new UpdateFeed(_http, feed ?? DefaultFeed, updates);
        _tried = ReadTried();
        _state = UpdateState.Resolve(_running, _tried, null, false, false);
    }

    /// <summary>Raised on any thread when <see cref="State"/> has changed.</summary>
    public event Action? Changed;

    public UpdateState State => _state;

    /// <summary>
    /// The installer was already on disk when this run found it, so nobody was around for the download.
    /// </summary>
    public bool InstallerLeftOver
    {
        get
        {
            lock (_gate)
            {
                return _installerLeftOver;
            }
        }
    }

    /// <summary>The feed from <see cref="FeedVariable"/> when it is set, for tests. Otherwise the release feed.</summary>
    public static Uri FeedFromEnvironment()
    {
        var text = Environment.GetEnvironmentVariable(FeedVariable);
        if (string.IsNullOrWhiteSpace(text))
        {
            return DefaultFeed;
        }

        if (Uri.TryCreate(text, UriKind.Absolute, out var feed))
        {
            return feed;
        }

        Log.Write($"{FeedVariable} is not an address and was ignored");
        return DefaultFeed;
    }

    public void Start()
    {
        if (_running != UpdateState.DevelopmentVersion)
        {
            _ = Task.Run(() => RunAsync(_stop.Token));
        }
    }

    /// <summary>Starts setup for the version in <see cref="State"/>. Writes the <c>tried</c> marker first, so a restart that goes wrong cannot loop.</summary>
    /// <param name="windowOpen">Setup opens the window again when it was open.</param>
    /// <returns>False when there is no installer to start yet. A check starts so that the next try can.</returns>
    public bool TryInstall(bool windowOpen)
    {
        try
        {
            lock (_gate)
            {
                if (!_state.CanInstall || _offer is null || !_offerReady || _offer.Version != _state.Available)
                {
                    _checkNow.Release();
                    return false;
                }

                var version = _offer.Version;
                var installer = _feed.InstallerPath(version);
                Directory.CreateDirectory(Path.GetDirectoryName(_triedPath)!);
                File.WriteAllText(_triedPath, version.ToString());
                _tried = version;
                Log.Write($"starting setup for {version}");
                var setup = StartSetup(installer, windowOpen);
                Show(new(UpdatePhase.Installing, _running, version));
                _ = ReportFailureAsync(setup);
                return true;
            }
        }
        catch (Exception e)
        {
            // Called from the tray's own thread, where an exception would end the app. Setup that cannot start is only logged.
            Log.Write($"setup could not be started: {e.Message}");
            lock (_gate)
            {
                Publish();
            }

            return false;
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _http.Dispose();
    }

    /// <summary>Setup replaces this process when it works, so mixr only sees it end when it did not.</summary>
    private async Task ReportFailureAsync(Process setup)
    {
        using (setup)
        {
            await setup.WaitForExitAsync();
            Log.Write($"setup ended with code {setup.ExitCode} and did not replace mixr");
        }

        lock (_gate)
        {
            Publish();
        }
    }

    private Process StartSetup(string installer, bool windowOpen)
    {
        var arguments = string.Create(
            CultureInfo.InvariantCulture,
            $"/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- /LOG=\"{_logPath}\" /update={(windowOpen ? "window" : "tray")}");
        return Process.Start(new ProcessStartInfo(installer, arguments) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(installer)! })!;
    }

    private Version? ReadTried()
    {
        try
        {
            return UpdateManifest.TryParseVersion(File.ReadAllText(_triedPath).Trim(), out var version) ? version : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private async Task RunAsync(CancellationToken stop)
    {
        var failures = 0;
        while (!stop.IsCancellationRequested)
        {
            TimeSpan wait;
            try
            {
                await CheckAsync(stop);
                failures = 0;
                wait = CheckEvery;
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e)
            {
                // An update that cannot be fetched must never reach the routing, whatever the reason.
                Log.Write($"update check failed: {e.Message}");
                lock (_gate)
                {
                    _checkFailed = true;
                    Publish();
                }

                wait = failures++ == 0 ? RetrySoon : RetryLater;
            }

            try
            {
                await _checkNow.WaitAsync(wait, stop);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private async Task CheckAsync(CancellationToken stop)
    {
        var manifest = await _feed.ReadManifestAsync(stop);
        if (manifest.Version <= _running)
        {
            _feed.Delete(null);
            Offer(null, ready: false);
            return;
        }

        var ready = _feed.HasInstaller(manifest);
        lock (_gate)
        {
            if (_offer?.Version != manifest.Version)
            {
                _installerLeftOver = ready;
            }
        }

        Offer(manifest, ready);
        if (!ready)
        {
            await _feed.DownloadAsync(manifest, stop);
            Offer(manifest, ready: true);
        }

        _feed.Delete(manifest.Version);
    }

    private void Offer(UpdateManifest? manifest, bool ready)
    {
        lock (_gate)
        {
            _offer = manifest;
            _offerReady = ready;
            _checkFailed = false;
            Publish();
        }
    }

    /// <summary>Call with the lock held.</summary>
    private void Publish() => Show(UpdateState.Resolve(_running, _tried, _offer?.Version, _offerReady, _checkFailed));

    private void Show(UpdateState next)
    {
        if (next == _state)
        {
            return;
        }

        _state = next;
        try
        {
            Changed?.Invoke();
        }
        catch (Exception e) when (e is InvalidOperationException or ObjectDisposedException)
        {
            Log.Write($"the update state could not be shown: {e.Message}");
        }
    }
}
