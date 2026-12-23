using System.Globalization;
using System.Text.Json;

namespace Mixr.Core.Updates;

/// <summary>What <c>update.json</c> says about the newest release.</summary>
/// <param name="Version">Three numbers, such as 0.1.42.</param>
/// <param name="Sha256">64 lowercase hex digits of <c>mixr-setup.exe</c>.</param>
public sealed record UpdateManifest(Version Version, string Sha256)
{
    private const int HashLength = 64;

    /// <returns>Null when the text is not a manifest this app accepts.</returns>
    public static UpdateManifest? TryParse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement is { ValueKind: JsonValueKind.Object } root
                && root.TryGetProperty("version", out var version) && version.ValueKind == JsonValueKind.String
                && root.TryGetProperty("sha256", out var hash) && hash.ValueKind == JsonValueKind.String
                && TryParseVersion(version.GetString(), out var number)
                && hash.GetString() is { Length: HashLength } digits && digits.All(char.IsAsciiHexDigit))
            {
                return new UpdateManifest(number, digits.ToLowerInvariant());
            }
        }
        catch (JsonException)
        {
        }

        return null;
    }

    public string ToJson() => $$"""{"version":"{{Version}}","sha256":"{{Sha256}}"}""";

    /// <summary>Accepts exactly <c>major.minor.build</c>, so that two spellings of one release cannot differ.</summary>
    public static bool TryParseVersion(string? text, out Version version)
    {
        version = new Version();
        if (text is null || text.Count(c => c == '.') != 2 || !text.All(c => char.IsAsciiDigit(c) || c == '.'))
        {
            return false;
        }

        if (!Version.TryParse(text, out var parsed))
        {
            return false;
        }

        version = parsed;
        return true;
    }

    /// <summary>Drops the fourth number that the build adds, so a running 0.1.42.0 equals a released 0.1.42.</summary>
    public static Version Normalize(Version version) => new(version.Major, version.Minor, Math.Max(version.Build, 0));

    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Version} ({Sha256[..8]})");
}
