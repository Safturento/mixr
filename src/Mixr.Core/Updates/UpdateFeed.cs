using System.Security.Cryptography;

namespace Mixr.Core.Updates;

/// <summary>Reads the release manifest and keeps the downloaded installers in one folder. Knows nothing about Windows.</summary>
public sealed class UpdateFeed(HttpClient http, Uri feed, string folder)
{
    public const string InstallerName = "mixr-setup.exe";
    public const string TriedName = "tried";
    private const string ReadyName = "ready.json";
    private const int MaxManifestBytes = 64 * 1024;
    private static readonly TimeSpan ManifestPatience = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan DownloadPatience = TimeSpan.FromMinutes(15);

    /// <exception cref="InvalidDataException">The feed answered with something that is not a manifest.</exception>
    /// <exception cref="HttpRequestException">The feed could not be reached.</exception>
    public async Task<UpdateManifest> ReadManifestAsync(CancellationToken cancel)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(ManifestPatience);
        using var response = await http.GetAsync(feed, HttpCompletionOption.ResponseHeadersRead, limit.Token);
        response.EnsureSuccessStatusCode();
        await using var body = await response.Content.ReadAsStreamAsync(limit.Token);
        var buffer = new byte[MaxManifestBytes + 1];
        var length = 0;
        while (length < buffer.Length && await body.ReadAsync(buffer.AsMemory(length), limit.Token) is var read and > 0)
        {
            length += read;
        }

        return length <= MaxManifestBytes && UpdateManifest.TryParse(System.Text.Encoding.UTF8.GetString(buffer, 0, length))
            is { } manifest
            ? manifest
            : throw new InvalidDataException("The update manifest is not valid.");
    }

    public string InstallerPath(Version version) => Path.Combine(folder, $"mixr-setup-{version}.exe");

    /// <summary>True when the installer for this release is on disk and its hash is right.</summary>
    public bool HasInstaller(UpdateManifest manifest)
    {
        try
        {
            using var file = File.OpenRead(InstallerPath(manifest.Version));
            return Convert.ToHexStringLower(SHA256.HashData(file)) == manifest.Sha256;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>The release an earlier run downloaded, without asking the feed. Null when there is none or its installer is damaged.</summary>
    public UpdateManifest? ReadReady()
    {
        try
        {
            return UpdateManifest.TryParse(File.ReadAllText(Path.Combine(folder, ReadyName))) is { } manifest && HasInstaller(manifest) ? manifest : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Lets the next run find this download with <see cref="ReadReady"/>.</summary>
    public void MarkReady(UpdateManifest manifest) => File.WriteAllText(Path.Combine(folder, ReadyName), manifest.ToJson());

    /// <summary>Downloads through a <c>.part</c> file and renames it when the hash is right.</summary>
    /// <exception cref="InvalidDataException">The hash differs. A new release can appear between the two downloads, and the next check repairs it.</exception>
    public async Task DownloadAsync(UpdateManifest manifest, CancellationToken cancel)
    {
        Directory.CreateDirectory(folder);
        var target = InstallerPath(manifest.Version);
        var part = target + ".part";
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            limit.CancelAfter(DownloadPatience);
            using var response = await http.GetAsync(new Uri(feed, InstallerName), HttpCompletionOption.ResponseHeadersRead, limit.Token);
            response.EnsureSuccessStatusCode();
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var body = await response.Content.ReadAsStreamAsync(limit.Token))
            await using (var file = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                var buffer = new byte[81920];
                while (await body.ReadAsync(buffer, limit.Token) is var read and > 0)
                {
                    hash.AppendData(buffer, 0, read);
                    await file.WriteAsync(buffer.AsMemory(0, read), limit.Token);
                }
            }

            if (Convert.ToHexStringLower(hash.GetHashAndReset()) != manifest.Sha256)
            {
                throw new InvalidDataException("The downloaded installer does not match the manifest.");
            }

            File.Move(part, target, overwrite: true);
        }
        finally
        {
            File.Delete(part);
        }
    }

    /// <summary>Deletes every file except what belongs to <paramref name="keep"/> and the <c>tried</c> marker.</summary>
    public void Delete(Version? keep)
    {
        if (!Directory.Exists(folder))
        {
            return;
        }

        string[] kept = keep is null ? [TriedName] : [TriedName, ReadyName, Path.GetFileName(InstallerPath(keep))];
        foreach (var path in Directory.EnumerateFiles(folder).Where(p => !kept.Contains(Path.GetFileName(p))))
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Setup may still be running from it. The next check deletes it.
            }
        }
    }
}
