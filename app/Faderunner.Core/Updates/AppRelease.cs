using System.Text.Json;

namespace Faderunner.Core.Updates;

/// <summary>A release of the app, as GitHub's "latest release" answer gives it (docs/releases.md).</summary>
/// <param name="Notes">What changed, a line for each merged change.</param>
/// <param name="Download">The address in GitHub's API that the zip is fetched from.</param>
/// <param name="Sha256">What the zip has to hash to, in upper-case hex.</param>
public sealed record AppRelease(Version Version, string Notes, Uri Download, long Size, string Sha256)
{
    /// <summary>The name .github/workflows/release.yml gives the zip.</summary>
    public const string ZipName = "Faderunner.zip";

    /// <summary>Reads GitHub's answer. Null, with the reason, for a release this app cannot install.</summary>
    public static AppRelease? Parse(string json, out string? why)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;
            string tag = root.GetProperty("tag_name").GetString() ?? string.Empty;
            if (!TryVersion(tag, out Version? version))
            {
                why = $"The latest release is called \"{tag}\", which is not a version.";
                return null;
            }
            foreach (JsonElement asset in root.GetProperty("assets").EnumerateArray())
            {
                if (asset.GetProperty("name").GetString() != ZipName)
                {
                    continue;
                }
                const string Kind = "sha256:";
                string digest = asset.TryGetProperty("digest", out JsonElement d) ? d.GetString() ?? string.Empty : string.Empty;
                if (!digest.StartsWith(Kind, StringComparison.Ordinal) || digest.Length != Kind.Length + 64)
                {
                    why = $"Release {tag} has no checksum, so its download could not be checked.";
                    return null;
                }
                // The token goes to this address: GitHub's API over TLS and nowhere else.
                var address = new Uri(asset.GetProperty("url").GetString() ?? string.Empty);
                if (address.Scheme != Uri.UriSchemeHttps || address.Host != "api.github.com")
                {
                    why = $"Release {tag} is to be fetched from {address.Host}, which is not GitHub's API.";
                    return null;
                }
                string notes = root.TryGetProperty("body", out JsonElement body) ? body.GetString() ?? string.Empty : string.Empty;
                why = null;
                return new AppRelease(version, notes.Trim(), address, asset.GetProperty("size").GetInt64(), digest[Kind.Length..].ToUpperInvariant());
            }
            why = $"Release {tag} has no {ZipName}.";
            return null;
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            why = "GitHub's answer could not be read: " + ex.Message;
            return null;
        }
    }

    /// <summary>"v1.0.12" or "1.0.12" as 1.0.12; three numbers and nothing else.</summary>
    public static bool TryVersion(string text, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Version? version) =>
        Version.TryParse(text.StartsWith('v') ? text[1..] : text, out version) && version.Build >= 0 && version.Revision < 0;
}
