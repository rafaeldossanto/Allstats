using System.Net.Http.Headers;
using System.Text.Json;

namespace Allstats.Core.Updates;

/// <summary>A published release that is newer than the running app and carries an installer, before its checksum is known.</summary>
/// <param name="Version">The release version.</param>
/// <param name="Installer">The installer address.</param>
/// <param name="Digest">The SHA-256 GitHub computed for the installer (upper case hex), or <c>null</c> when it did not report one.</param>
/// <param name="ChecksumFile">The address of the <c>.sha256</c> file of the release, or <c>null</c>.</param>
/// <param name="SignatureFile">The address of the owner's <c>.sig</c> file of the release, or <c>null</c>.</param>
public sealed record ReleaseCandidate(Version Version, Uri Installer, string? Digest, Uri? ChecksumFile, Uri? SignatureFile);

/// <summary>
/// The releases of Allstats on GitHub, through the public API and without any token. Only a <b>published</b> release counts:
/// a draft is invisible to the public API and, as a second guard, a draft or a prerelease is ignored here too. A release
/// counts only with the owner's signature file; the <see cref="Updater"/> checks the signature.
/// </summary>
public sealed class GitHubReleases : IUpdateSource
{
    /// <summary>The public repository that holds the releases. It is a public address, not a secret.</summary>
    public const string DefaultRepository = "rafaeldossanto/Allstats";

    /// <summary>The installer each release carries, built by <c>installer/build.ps1</c>.</summary>
    public const string InstallerName = "Allstats-Setup.exe";

    /// <summary>The file with the installer's SHA-256, next to it.</summary>
    public const string ChecksumName = "Allstats-Setup.exe.sha256";

    /// <summary>The owner's signature of the version and the installer's SHA-256 (<see cref="ReleaseSignature"/>), next to it.</summary>
    public const string SignatureName = "Allstats-Setup.exe.sig";

    private const string DigestPrefix = "sha256:";
    private const int MaxSmallFileBytes = 1024;

    private readonly HttpClient _http;
    private readonly string _repository;

    /// <summary>Creates the source over a client (a fake handler in tests).</summary>
    public GitHubReleases(HttpClient http, string repository = DefaultRepository)
    {
        _http = http;
        _repository = repository;
    }

    /// <summary>One client for the app: GitHub asks every caller to say who it is. No telemetry, no account.</summary>
    public static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Allstats-Updater", "1"));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }

    /// <inheritdoc />
    public async Task<AvailableUpdate?> NewerThanAsync(Version current, CancellationToken cancellationToken)
    {
        try
        {
            using HttpResponseMessage response = await _http.GetAsync(
                new Uri($"https://api.github.com/repos/{_repository}/releases/latest"), cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            string json = await response.Content.ReadAsStringAsync(cancellationToken);
            if (Parse(json, current) is not { } candidate)
            {
                return null;
            }

            string? sha = candidate.Digest;
            if (sha is null && candidate.ChecksumFile is { } file)
            {
                sha = ParseChecksumFile(await ReadSmallFileAsync(file, cancellationToken));
            }

            if (sha is null || candidate.SignatureFile is not { } signatureFile)
            {
                return null;
            }

            string? signature = ReleaseSignature.ParseFile(await ReadSmallFileAsync(signatureFile, cancellationToken));
            return signature is null ? null : new AvailableUpdate(candidate.Version, candidate.Installer, sha, signature);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or IOException or InvalidDataException)
        {
            // No network, a timeout or an answer that is not what the API says: there is simply no update to offer now.
            return null;
        }
    }

    /// <summary>
    /// Reads a release as GitHub describes it and keeps it only when it is published, newer than <paramref name="current"/>
    /// and carries the installer on <c>github.com</c>.
    /// </summary>
    public static ReleaseCandidate? Parse(string json, Version current)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || Flag(root, "draft") || Flag(root, "prerelease"))
        {
            return null;
        }

        string? tag = Text(root, "tag_name");
        if (!Version.TryParse(tag?.TrimStart('v', 'V'), out Version? version) || Comparable(version) <= Comparable(current))
        {
            return null;
        }

        Uri? installer = null;
        string? digest = null;
        Uri? checksum = null;
        Uri? signature = null;
        if (root.TryGetProperty("assets", out JsonElement assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement asset in assets.EnumerateArray())
            {
                string? name = Text(asset, "name");
                Uri? url = GitHubUri(Text(asset, "browser_download_url"));
                if (name == InstallerName && url is not null)
                {
                    installer = url;
                    digest = NormalizeDigest(Text(asset, "digest"));
                }
                else if (name == ChecksumName && url is not null)
                {
                    checksum = url;
                }
                else if (name == SignatureName && url is not null)
                {
                    signature = url;
                }
            }
        }

        return installer is null ? null : new ReleaseCandidate(version, installer, digest, checksum, signature);
    }

    /// <summary>"1.4" and "1.4.0" are the same version.</summary>
    public static Version Comparable(Version version) => new(version.Major, version.Minor, Math.Max(0, version.Build));

    /// <summary>The 64 hex characters of a checksum file (<c>hash  file name</c>), in upper case, or <c>null</c> when it is not one.</summary>
    public static string? ParseChecksumFile(string text)
    {
        string first = text.Split([' ', '\t', '\r', '\n', '*'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? string.Empty;
        return IsSha256(first) ? first.ToUpperInvariant() : null;
    }

    // A checksum or signature file: at most 1 KB is read, and a failed answer reads as empty.
    private async Task<string> ReadSmallFileAsync(Uri file, CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await _http.GetAsync(file, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return string.Empty;
        }

        await using Stream body = await response.Content.ReadAsStreamAsync(cancellationToken);
        var buffer = new byte[MaxSmallFileBytes];
        int read = 0;
        int n;
        while (read < buffer.Length && (n = await body.ReadAsync(buffer.AsMemory(read), cancellationToken)) > 0)
        {
            read += n;
        }

        return System.Text.Encoding.ASCII.GetString(buffer, 0, read);
    }

    private static string? NormalizeDigest(string? digest)
    {
        if (digest is null || !digest.StartsWith(DigestPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string hex = digest[DigestPrefix.Length..];
        return IsSha256(hex) ? hex.ToUpperInvariant() : null;
    }

    private static bool IsSha256(string text) => text.Length == 64 && text.All(Uri.IsHexDigit);

    private static Uri? GitHubUri(string? text) =>
        Uri.TryCreate(text, UriKind.Absolute, out Uri? uri) && uri.Scheme == Uri.UriSchemeHttps && uri.Host == "github.com" ? uri : null;

    private static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static bool Flag(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.True;
}
