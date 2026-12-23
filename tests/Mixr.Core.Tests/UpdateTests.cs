using System.Net;
using System.Security.Cryptography;
using System.Text;
using Mixr.Core.Updates;

namespace Mixr.Core.Tests;

public class UpdateManifestTests
{
    private static readonly string Hash = new('a', 64);

    [Fact]
    public void A_good_manifest_is_typed()
    {
        var manifest = UpdateManifest.TryParse($$"""{"version":"0.1.42","sha256":"{{Hash.ToUpperInvariant()}}"}""");

        Assert.Equal(new Version(0, 1, 42), manifest?.Version);
        Assert.Equal(Hash, manifest?.Sha256);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("""{"version":"0.1.42"}""")]
    [InlineData("""{"version":42,"sha256":"HASH"}""")]
    [InlineData("""{"version":"0.1","sha256":"HASH"}""")]
    [InlineData("""{"version":"0.1.42.7","sha256":"HASH"}""")]
    [InlineData("""{"version":"v0.1.42","sha256":"HASH"}""")]
    [InlineData("""{"version":"0.1.-2","sha256":"HASH"}""")]
    [InlineData("""{"version":"0.1.42","sha256":"abc"}""")]
    [InlineData("""{"version":"0.1.42","sha256":"zzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzz"}""")]
    public void A_malformed_manifest_is_not_a_manifest(string json) =>
        Assert.Null(UpdateManifest.TryParse(json.Replace("HASH", Hash, StringComparison.Ordinal)));

    [Fact]
    public void The_running_version_has_no_fourth_number()
    {
        Assert.Equal(new Version(0, 1, 42), UpdateManifest.Normalize(new Version(0, 1, 42, 0)));
        Assert.Equal(new Version(1, 0, 0), UpdateManifest.Normalize(new Version(1, 0)));
    }
}

public class UpdateStateTests
{
    private static readonly Version Running = new(0, 1, 40);
    private static readonly Version Next = new(0, 1, 41);

    [Fact]
    public void A_development_build_never_updates()
    {
        var state = UpdateState.Resolve(UpdateState.DevelopmentVersion, null, Next, true, true);

        Assert.Equal(UpdatePhase.Development, state.Phase);
        Assert.Null(state.Available);
    }

    [Theory]
    [InlineData(null, false, false, UpdatePhase.Current)]
    [InlineData(null, false, true, UpdatePhase.CouldNotCheck)]
    [InlineData("0.1.40", false, false, UpdatePhase.Current)]
    [InlineData("0.1.39", false, false, UpdatePhase.Current)]
    [InlineData("0.1.41", false, false, UpdatePhase.Downloading)]
    [InlineData("0.1.41", false, true, UpdatePhase.CouldNotCheck)]
    [InlineData("0.1.41", true, false, UpdatePhase.Ready)]
    [InlineData("0.1.41", true, true, UpdatePhase.Ready)]
    public void The_phase_follows_what_the_feed_said(string? offer, bool ready, bool failed, UpdatePhase expected) =>
        Assert.Equal(expected, UpdateState.Resolve(Running, null, offer is null ? null : Version.Parse(offer), ready, failed).Phase);

    [Fact]
    public void A_version_that_was_tried_and_did_not_install_waits_for_the_person()
    {
        var state = UpdateState.Resolve(Running, Next, Next, true, false);

        Assert.Equal(new UpdateState(UpdatePhase.DidNotInstall, Running, Next), state);
        Assert.True(state.CanInstall);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("0.1.40", false)]
    [InlineData("0.1.41", true)]
    public void It_stays_so_when_the_feed_has_nothing_newer_or_cannot_be_reached(string? offer, bool failed) =>
        Assert.Equal(UpdatePhase.DidNotInstall, UpdateState.Resolve(Running, Next, offer is null ? null : Version.Parse(offer), false, failed).Phase);

    [Fact]
    public void A_newer_release_gets_its_own_automatic_try()
    {
        var newer = new Version(0, 1, 42);

        Assert.Equal(new UpdateState(UpdatePhase.Downloading, Running, newer), UpdateState.Resolve(Running, Next, newer, false, false));
        Assert.Equal(new UpdateState(UpdatePhase.Ready, Running, newer), UpdateState.Resolve(Running, Next, newer, true, false));
    }

    [Fact]
    public void A_marker_that_the_running_version_has_caught_up_with_is_ignored()
    {
        Assert.Equal(UpdatePhase.Current, UpdateState.Resolve(Next, Next, null, false, false).Phase);
        Assert.Equal(UpdatePhase.Current, UpdateState.Resolve(Next, Running, Next, true, false).Phase);
    }
}

public class UpdatePolicyTests
{
    private static readonly UpdateState Ready = new(UpdatePhase.Ready, new Version(0, 1, 40), new Version(0, 1, 41));
    private static readonly TimeSpan Long = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan Short = TimeSpan.FromSeconds(30);

    [Fact]
    public void It_installs_after_two_quiet_minutes() =>
        Assert.True(UpdatePolicy.ShouldInstall(Ready, false, TimeSpan.FromMinutes(2), Long, false));

    [Fact]
    public void It_waits_while_a_route_carried_sound_recently() =>
        Assert.False(UpdatePolicy.ShouldInstall(Ready, false, TimeSpan.FromSeconds(119), Long, false));

    [Fact]
    public void It_waits_while_the_window_is_open() =>
        Assert.False(UpdatePolicy.ShouldInstall(Ready, true, Long, Long, true));

    [Fact]
    public void A_left_over_installer_goes_in_right_after_sign_in_even_when_a_microphone_never_goes_quiet() =>
        Assert.True(UpdatePolicy.ShouldInstall(Ready, false, Short, Short, true));

    [Fact]
    public void A_left_over_installer_does_not_skip_the_wait_later() =>
        Assert.False(UpdatePolicy.ShouldInstall(Ready, false, Short, Long, true));

    [Fact]
    public void An_installer_fetched_in_this_run_does_not_skip_the_wait() =>
        Assert.False(UpdatePolicy.ShouldInstall(Ready, false, Short, Short, false));

    [Theory]
    [InlineData(UpdatePhase.Development)]
    [InlineData(UpdatePhase.Current)]
    [InlineData(UpdatePhase.CouldNotCheck)]
    [InlineData(UpdatePhase.Downloading)]
    [InlineData(UpdatePhase.DidNotInstall)]
    public void Only_a_ready_installer_goes_in_by_itself(UpdatePhase phase) =>
        Assert.False(UpdatePolicy.ShouldInstall(Ready with { Phase = phase }, false, Long, Long, true));
}

public sealed class UpdateFeedTests : IDisposable
{
    private static readonly Uri Feed = new("https://example.test/releases/latest/download/update.json");
    private static readonly byte[] Installer = Encoding.ASCII.GetBytes("pretend setup program");

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "mixr-feed-" + Guid.NewGuid().ToString("N"));
    private readonly UpdateManifest _manifest = new(new Version(0, 1, 41), Convert.ToHexStringLower(SHA256.HashData(Installer)));
    private readonly Dictionary<Uri, byte[]> _site = [];

    public UpdateFeedTests()
    {
        _site[Feed] = Encoding.ASCII.GetBytes($$"""{"version":"0.1.41","sha256":"{{_manifest.Sha256}}"}""");
        _site[new Uri(Feed, "mixr-setup.exe")] = Installer;
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Fact]
    public async Task The_manifest_comes_from_the_feed()
    {
        Assert.Equal(_manifest, await OpenFeed().ReadManifestAsync(default));
    }

    [Fact]
    public async Task A_manifest_that_is_not_valid_is_an_error()
    {
        _site[Feed] = Encoding.ASCII.GetBytes("<html>rate limited</html>");

        await Assert.ThrowsAsync<InvalidDataException>(() => OpenFeed().ReadManifestAsync(default));
    }

    [Fact]
    public async Task A_missing_feed_is_an_error()
    {
        _site.Remove(Feed);

        await Assert.ThrowsAsync<HttpRequestException>(() => OpenFeed().ReadManifestAsync(default));
    }

    [Fact]
    public async Task The_installer_is_checked_and_named_by_version()
    {
        var feed = OpenFeed();
        Assert.False(feed.HasInstaller(_manifest));

        await feed.DownloadAsync(_manifest, default);

        Assert.Equal(Installer, await File.ReadAllBytesAsync(Path.Combine(_folder, "mixr-setup-0.1.41.exe")));
        Assert.True(feed.HasInstaller(_manifest));
        Assert.Equal(["mixr-setup-0.1.41.exe"], Directory.GetFiles(_folder).Select(Path.GetFileName));
    }

    [Fact]
    public async Task An_installer_with_the_wrong_hash_is_thrown_away()
    {
        _site[new Uri(Feed, "mixr-setup.exe")] = Encoding.ASCII.GetBytes("a newer release");

        await Assert.ThrowsAsync<InvalidDataException>(() => OpenFeed().DownloadAsync(_manifest, default));

        Assert.Empty(Directory.GetFiles(_folder));
    }

    [Fact]
    public void A_file_that_does_not_match_is_not_an_installer()
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(Path.Combine(_folder, "mixr-setup-0.1.41.exe"), "half a file");

        Assert.False(OpenFeed().HasInstaller(_manifest));
    }

    [Fact]
    public void Other_versions_and_leftovers_are_deleted_but_the_marker_stays()
    {
        Directory.CreateDirectory(_folder);
        foreach (var name in new[] { "mixr-setup-0.1.40.exe", "mixr-setup-0.1.41.exe", "mixr-setup-0.1.42.exe.part", "tried" })
        {
            File.WriteAllText(Path.Combine(_folder, name), "x");
        }

        OpenFeed().Delete(new Version(0, 1, 41));

        Assert.Equal(["mixr-setup-0.1.41.exe", "tried"], Directory.GetFiles(_folder).Select(Path.GetFileName).Order());

        OpenFeed().Delete(null);

        Assert.Equal(["tried"], Directory.GetFiles(_folder).Select(Path.GetFileName));
    }

    [Fact]
    public void Deleting_in_a_folder_that_does_not_exist_is_fine() => OpenFeed().Delete(null);

    private UpdateFeed OpenFeed() => new(new HttpClient(new Site(_site)), Feed, _folder);

    private sealed class Site(Dictionary<Uri, byte[]> files) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(files.TryGetValue(request.RequestUri!, out var body)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) }
                : new HttpResponseMessage(HttpStatusCode.NotFound));
    }
}

public class UpdateWireTests
{
    [Fact]
    public void The_window_gets_a_phase_and_plain_version_numbers()
    {
        var json = Wire.Write(new UpdateState(UpdatePhase.DidNotInstall, new Version(0, 1, 40), new Version(0, 1, 41)));

        Assert.Equal("""{"phase":"didNotInstall","running":"0.1.40","available":"0.1.41","canInstall":true}""", json);
    }

    [Fact]
    public void Install_now_is_a_message_from_the_window() =>
        Assert.IsType<UiMessage.InstallUpdate>(Wire.Read("""{"type":"installUpdate"}"""));
}
