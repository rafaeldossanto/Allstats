using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using Allstats.Core.Config;
using Allstats.Core.Updates;
using Allstats.Tests.Support;
using Microsoft.Extensions.Time.Testing;

namespace Allstats.Tests.Updates;

internal sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
{
    public List<HttpRequestMessage> Requests { get; } = [];

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        return Task.FromResult(respond(request));
    }
}

internal sealed class FakeUpdateSource : IUpdateSource
{
    public AvailableUpdate? Result { get; set; }

    public Exception? Failure { get; set; }

    public int Calls { get; private set; }

    public Task<AvailableUpdate?> NewerThanAsync(Version current, CancellationToken cancellationToken)
    {
        Calls++;
        return Failure is null ? Task.FromResult(Result) : Task.FromException<AvailableUpdate?>(Failure);
    }
}

/// <summary>A release signing key made for the tests (never the owner's), and its public half as the app would carry it.</summary>
internal static class TestSigner
{
    private static readonly ECDsa Owner = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    public static ReleaseSigningKey Key { get; } = ReleaseSigningKey.FromPem(Owner.ExportSubjectPublicKeyInfoPem());

    public static string Sign(Version version, string sha256)
    {
        lock (Owner)
        {
            return ReleaseSignature.Sign(Owner, version, sha256);
        }
    }

    public static string SignWithAnotherKey(Version version, string sha256)
    {
        using ECDsa other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return ReleaseSignature.Sign(other, version, sha256);
    }
}

public class GitHubReleasesTests
{
    private const string Repository = "example/allstats";
    private const string Digest = "sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
    private static readonly string Signature = Convert.ToBase64String(new byte[64]);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Release(
        string tag = "v1.2.0",
        bool draft = false,
        bool prerelease = false,
        string installerUrl = "https://github.com/example/allstats/releases/download/v1.2.0/Allstats-Setup.exe",
        string? digest = Digest,
        bool withChecksumAsset = false,
        bool withSignatureAsset = true)
    {
        string digestJson = digest is null ? string.Empty : $", \"digest\": \"{digest}\"";
        string checksum = withChecksumAsset
            ? ", { \"name\": \"Allstats-Setup.exe.sha256\", \"browser_download_url\": \"https://github.com/example/allstats/releases/download/v1.2.0/Allstats-Setup.exe.sha256\" }"
            : string.Empty;
        string signature = withSignatureAsset
            ? ", { \"name\": \"Allstats-Setup.exe.sig\", \"browser_download_url\": \"https://github.com/example/allstats/releases/download/v1.2.0/Allstats-Setup.exe.sig\" }"
            : string.Empty;
        return $$"""
            { "tag_name": "{{tag}}", "draft": {{draft.ToString().ToLowerInvariant()}}, "prerelease": {{prerelease.ToString().ToLowerInvariant()}},
              "assets": [
                { "name": "Allstats-Setup.exe", "browser_download_url": "{{installerUrl}}"{{digestJson}} }
                {{checksum}}
                {{signature}}
              ] }
            """;
    }

    private static (GitHubReleases Source, FakeHandler Handler) Source(Func<HttpRequestMessage, HttpResponseMessage> respond)
    {
        var handler = new FakeHandler(respond);
        var client = new HttpClient(handler);
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Allstats-Updater/1");
        return (new GitHubReleases(client, Repository), handler);
    }

    private static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    // The API answers with the release; the files of the release answer by their name (the signature by default).
    private static Func<HttpRequestMessage, HttpResponseMessage> Serve(string release, string? checksum = null, string? signature = null) => request =>
    {
        string path = request.RequestUri!.AbsolutePath;
        string? text = request.RequestUri.Host == "api.github.com" ? release
            : path.EndsWith(".sha256", StringComparison.Ordinal) ? checksum
            : path.EndsWith(".sig", StringComparison.Ordinal) ? signature ?? Signature
            : null;
        return text is null ? new HttpResponseMessage(HttpStatusCode.NotFound) : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(text) };
    };

    // ---- comparing versions ----

    [Theory]
    [InlineData("v1.2.0", "1.1.0", true)]
    [InlineData("v1.2.0", "1.2.0", false)]
    [InlineData("v1.2.0", "1.2", false)]
    [InlineData("v1.2", "1.2.0", false)]
    [InlineData("1.2.1", "1.2.0", true)]
    [InlineData("v1.2.0", "1.10.0", false)]
    [InlineData("v1.10.0", "1.9.0", true)]
    [InlineData("v2.0.0", "1.99.99", true)]
    [InlineData("v1.0.0", "1.0.0.5", false)]
    public void A_release_is_offered_only_when_its_version_is_newer(string tag, string current, bool offered)
    {
        ReleaseCandidate? candidate = GitHubReleases.Parse(Release(tag: tag), Version.Parse(current));

        Assert.Equal(offered, candidate is not null);
    }

    [Theory]
    [InlineData("nightly")]
    [InlineData("v1.2.0-rc1")]
    [InlineData("")]
    public void A_tag_that_is_not_a_version_is_ignored(string tag)
    {
        Assert.Null(GitHubReleases.Parse(Release(tag: tag), new Version(1, 0, 0)));
    }

    // ---- what counts as a release ----

    [Fact]
    public void A_draft_is_ignored()
    {
        Assert.Null(GitHubReleases.Parse(Release(draft: true), new Version(1, 0, 0)));
    }

    [Fact]
    public void A_prerelease_is_ignored()
    {
        Assert.Null(GitHubReleases.Parse(Release(prerelease: true), new Version(1, 0, 0)));
    }

    [Fact]
    public void A_published_release_gives_the_installer_and_its_digest()
    {
        ReleaseCandidate candidate = Assert.IsType<ReleaseCandidate>(GitHubReleases.Parse(Release(), new Version(1, 0, 0)));

        Assert.Equal(new Version(1, 2, 0), candidate.Version);
        Assert.Equal("Allstats-Setup.exe", candidate.Installer.Segments[^1]);
        Assert.Equal(Digest["sha256:".Length..].ToUpperInvariant(), candidate.Digest);
        Assert.Equal("Allstats-Setup.exe.sig", candidate.SignatureFile?.Segments[^1]);
    }

    [Fact]
    public void A_release_without_the_installer_is_ignored()
    {
        const string json = """{ "tag_name": "v1.2.0", "draft": false, "prerelease": false, "assets": [ { "name": "other.zip", "browser_download_url": "https://github.com/example/allstats/x.zip" } ] }""";

        Assert.Null(GitHubReleases.Parse(json, new Version(1, 0, 0)));
    }

    [Theory]
    [InlineData("http://github.com/example/allstats/releases/download/v1.2.0/Allstats-Setup.exe")]
    [InlineData("https://downloads.example.com/Allstats-Setup.exe")]
    [InlineData("file:///C:/Allstats-Setup.exe")]
    [InlineData("not a url")]
    public void An_installer_that_is_not_on_https_github_is_ignored(string url)
    {
        Assert.Null(GitHubReleases.Parse(Release(installerUrl: url), new Version(1, 0, 0)));
    }

    [Theory]
    [InlineData("sha256:abc")]
    [InlineData("md5:0123456789abcdef0123456789abcdef")]
    [InlineData("sha256:zzzz456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef")]
    public void A_digest_that_is_not_a_sha256_is_not_trusted(string digest)
    {
        ReleaseCandidate candidate = Assert.IsType<ReleaseCandidate>(GitHubReleases.Parse(Release(digest: digest), new Version(1, 0, 0)));

        Assert.Null(candidate.Digest);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("\"text\"")]
    [InlineData("{}")]
    [InlineData("{ \"tag_name\": 7 }")]
    public void An_answer_that_is_not_a_release_gives_nothing(string json)
    {
        Assert.Null(GitHubReleases.Parse(json, new Version(1, 0, 0)));
    }

    // ---- through HTTP ----

    [Fact]
    public async Task It_asks_the_public_api_for_the_latest_release_without_any_token()
    {
        (GitHubReleases source, FakeHandler handler) = Source(Serve(Release()));

        AvailableUpdate? update = await source.NewerThanAsync(new Version(1, 0, 0), TestContext.Current.CancellationToken);

        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal("https://api.github.com/repos/example/allstats/releases/latest", handler.Requests[0].RequestUri!.ToString());
        Assert.EndsWith("/Allstats-Setup.exe.sig", handler.Requests[1].RequestUri!.ToString(), StringComparison.Ordinal);
        Assert.All(handler.Requests, request => Assert.Null(request.Headers.Authorization));
        Assert.All(handler.Requests, request => Assert.False(request.Headers.Contains("Cookie")));
        Assert.NotNull(update);
        Assert.Equal(new Version(1, 2, 0), update.Version);
        Assert.Equal(64, update.Sha256.Length);
        Assert.Equal(Signature, update.Signature);
    }

    [Fact]
    public async Task The_default_repository_is_the_public_one()
    {
        var handler = new FakeHandler(_ => Json(Release()));
        var source = new GitHubReleases(new HttpClient(handler));

        await source.NewerThanAsync(new Version(1, 0, 0), TestContext.Current.CancellationToken);

        Assert.Equal($"https://api.github.com/repos/{GitHubReleases.DefaultRepository}/releases/latest", handler.Requests[0].RequestUri!.ToString());
    }

    [Fact]
    public async Task A_draft_or_prerelease_from_the_api_gives_nothing()
    {
        (GitHubReleases draft, _) = Source(_ => Json(Release(draft: true)));
        (GitHubReleases pre, _) = Source(_ => Json(Release(prerelease: true)));

        Assert.Null(await draft.NewerThanAsync(new Version(1, 0, 0), TestContext.Current.CancellationToken));
        Assert.Null(await pre.NewerThanAsync(new Version(1, 0, 0), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Without_a_digest_it_reads_the_checksum_file_of_the_release()
    {
        string hash = new('a', 64);
        (GitHubReleases source, FakeHandler handler) = Source(Serve(Release(digest: null, withChecksumAsset: true), checksum: hash + "  Allstats-Setup.exe\n"));

        AvailableUpdate? update = await source.NewerThanAsync(new Version(1, 0, 0), TestContext.Current.CancellationToken);

        Assert.Equal(3, handler.Requests.Count);
        Assert.Equal(hash.ToUpperInvariant(), update?.Sha256);
    }

    [Fact]
    public async Task Without_a_digest_and_without_a_checksum_file_nothing_is_offered()
    {
        (GitHubReleases source, _) = Source(_ => Json(Release(digest: null)));

        Assert.Null(await source.NewerThanAsync(new Version(1, 0, 0), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_checksum_file_that_is_not_a_hash_offers_nothing()
    {
        (GitHubReleases source, _) = Source(Serve(Release(digest: null, withChecksumAsset: true), checksum: "<html>not found</html>"));

        Assert.Null(await source.NewerThanAsync(new Version(1, 0, 0), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_release_without_the_owner_signature_offers_nothing()
    {
        (GitHubReleases source, FakeHandler handler) = Source(Serve(Release(withSignatureAsset: false)));

        Assert.Null(await source.NewerThanAsync(new Version(1, 0, 0), Ct));
        Assert.Single(handler.Requests);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not base64!")]
    [InlineData("AAAA")]
    [InlineData("<html>not found</html>")]
    public async Task A_signature_file_that_holds_no_signature_offers_nothing(string text)
    {
        (GitHubReleases source, _) = Source(Serve(Release(), signature: text));

        Assert.Null(await source.NewerThanAsync(new Version(1, 0, 0), Ct));
    }

    [Fact]
    public async Task A_signature_file_that_cannot_be_read_offers_nothing()
    {
        (GitHubReleases source, _) = Source(request =>
            request.RequestUri!.Host == "api.github.com" ? Json(Release()) : new HttpResponseMessage(HttpStatusCode.NotFound));

        Assert.Null(await source.NewerThanAsync(new Version(1, 0, 0), Ct));
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task An_error_status_gives_nothing(HttpStatusCode status)
    {
        (GitHubReleases source, _) = Source(_ => Json("{}", status));

        Assert.Null(await source.NewerThanAsync(new Version(1, 0, 0), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task No_network_gives_nothing_and_does_not_throw()
    {
        (GitHubReleases source, _) = Source(_ => throw new HttpRequestException("no route"));

        Assert.Null(await source.NewerThanAsync(new Version(1, 0, 0), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_broken_answer_gives_nothing_and_does_not_throw()
    {
        (GitHubReleases source, _) = Source(_ => Json("{ not json"));

        Assert.Null(await source.NewerThanAsync(new Version(1, 0, 0), TestContext.Current.CancellationToken));
    }

    [Fact]
    public void A_checksum_file_is_read_in_the_usual_formats()
    {
        string hash = new('b', 64);

        Assert.Equal(hash.ToUpperInvariant(), GitHubReleases.ParseChecksumFile($"{hash}  Allstats-Setup.exe"));
        Assert.Equal(hash.ToUpperInvariant(), GitHubReleases.ParseChecksumFile($"{hash} *Allstats-Setup.exe\r\n"));
        Assert.Null(GitHubReleases.ParseChecksumFile("hello"));
        Assert.Null(GitHubReleases.ParseChecksumFile(string.Empty));
    }
}

public sealed class UpdaterTests : IDisposable
{
    private static readonly byte[] InstallerBytes = Encoding.ASCII.GetBytes("pretend this is an installer");

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "allstats-test-" + Guid.NewGuid().ToString("N"));
    private readonly FakeUpdateSource _source = new();
    private readonly FakeSettingsStore _settings = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 3, 9, 0, 0, TimeSpan.Zero));
    private readonly List<string> _launched = [];
    private FakeHandler _downloads = new(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(InstallerBytes) });
    private ReleaseSigningKey? _key = TestSigner.Key;

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    // A release the owner signed: the version and the SHA-256 of the installer it announces.
    private static AvailableUpdate Update(byte[]? bytes = null, Version? version = null)
    {
        Version announced = version ?? new Version(1, 2, 0);
        string sha256 = Convert.ToHexString(SHA256.HashData(bytes ?? InstallerBytes));
        return new AvailableUpdate(
            announced,
            new Uri("https://github.com/example/allstats/releases/download/v1.2.0/Allstats-Setup.exe"),
            sha256,
            TestSigner.Sign(announced, sha256));
    }

    private static string Sha256Of(string text) => Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(text)));

    private Updater Create(Version? current = null) => new(
        _source, new HttpClient(_downloads), _settings, _time, current ?? new Version(1, 0, 0), _key, _launched.Add, _folder);

    // ---- when it checks ----

    [Fact]
    public async Task A_check_with_a_newer_release_makes_it_available_but_runs_nothing()
    {
        _source.Result = Update();
        using Updater updater = Create();
        int changes = 0;
        updater.Changed += () => changes++;

        await updater.CheckAsync();

        Assert.Equal(UpdateStage.Available, updater.Stage);
        Assert.Equal(new Version(1, 2, 0), updater.Available?.Version);
        Assert.Equal(1, changes);
        Assert.Empty(_launched);
        Assert.Empty(_downloads.Requests);
    }

    [Fact]
    public async Task Nothing_newer_leaves_the_stage_alone()
    {
        _source.Result = null;
        using Updater updater = Create();

        await updater.CheckAsync();

        Assert.Equal(UpdateStage.None, updater.Stage);
        Assert.Null(updater.Available);
    }

    [Fact]
    public async Task With_the_check_switched_off_the_network_is_never_called()
    {
        await _settings.SaveAsync(new AllstatsSettings { Updates = new UpdateSettings { CheckEnabled = false } }, TestContext.Current.CancellationToken);
        _source.Result = Update();
        using Updater updater = Create();

        updater.Start();
        await updater.CheckAsync();
        _time.Advance(Updater.FirstCheckAfter);
        _time.Advance(Updater.CheckEvery);
        _time.Advance(Updater.CheckEvery);

        Assert.Equal(0, _source.Calls);
        Assert.Equal(UpdateStage.None, updater.Stage);
    }

    [Fact]
    public async Task Switching_the_check_back_on_makes_the_next_check_work()
    {
        await _settings.SaveAsync(new AllstatsSettings { Updates = new UpdateSettings { CheckEnabled = false } }, TestContext.Current.CancellationToken);
        _source.Result = Update();
        using Updater updater = Create();
        await updater.CheckAsync();
        Assert.Equal(0, _source.Calls);

        await _settings.SaveAsync(new AllstatsSettings(), TestContext.Current.CancellationToken);
        await updater.CheckAsync();

        Assert.Equal(1, _source.Calls);
        Assert.Equal(UpdateStage.Available, updater.Stage);
    }

    [Fact]
    public void The_check_is_on_by_default()
    {
        Assert.True(new AllstatsSettings().Updates.CheckEnabled);
        using Updater updater = Create();
        Assert.True(updater.CheckEnabled);
    }

    [Fact]
    public void It_checks_when_the_app_opens_and_then_every_24_hours()
    {
        using Updater updater = Create();
        updater.Start();
        Assert.Equal(0, _source.Calls);

        _time.Advance(Updater.FirstCheckAfter - TimeSpan.FromSeconds(1));
        Assert.Equal(0, _source.Calls);
        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(1, _source.Calls);

        _time.Advance(TimeSpan.FromHours(23));
        Assert.Equal(1, _source.Calls);
        _time.Advance(TimeSpan.FromHours(1));
        Assert.Equal(2, _source.Calls);
        _time.Advance(TimeSpan.FromHours(24));
        Assert.Equal(3, _source.Calls);
    }

    [Fact]
    public async Task No_network_does_not_break_anything()
    {
        _source.Failure = new HttpRequestException("no route");
        using Updater updater = Create();

        await updater.CheckAsync();

        Assert.Equal(UpdateStage.None, updater.Stage);
        Assert.Empty(_launched);
    }

    [Fact]
    public async Task The_same_update_announced_twice_is_one_change()
    {
        _source.Result = Update();
        using Updater updater = Create();
        int changes = 0;
        updater.Changed += () => changes++;

        await updater.CheckAsync();
        await updater.CheckAsync();

        Assert.Equal(1, changes);
    }

    // ---- the owner's signature ----

    [Fact]
    public async Task A_release_signed_with_another_key_is_never_offered()
    {
        AvailableUpdate update = Update();
        _source.Result = update with { Signature = TestSigner.SignWithAnotherKey(update.Version, update.Sha256) };
        using Updater updater = Create();

        await updater.CheckAsync();

        Assert.Equal(UpdateStage.None, updater.Stage);
        Assert.Null(updater.Available);
    }

    [Fact]
    public async Task A_signature_moved_to_another_version_is_never_offered()
    {
        AvailableUpdate older = Update(version: new Version(1, 1, 0));
        _source.Result = older with { Version = new Version(1, 2, 0) };
        using Updater updater = Create();

        await updater.CheckAsync();

        Assert.Null(updater.Available);
    }

    [Fact]
    public async Task An_installer_swapped_after_signing_is_never_offered_nor_downloaded()
    {
        // Whoever changes the release on GitHub can swap the installer and its hash, but not the owner's signature.
        _source.Result = Update() with { Sha256 = Sha256Of("another installer") };
        using Updater updater = Create();

        await updater.CheckAsync();
        await updater.InstallAsync();

        Assert.Null(updater.Available);
        Assert.Empty(_downloads.Requests);
        Assert.Empty(_launched);
    }

    [Fact]
    public async Task A_broken_signature_is_never_offered()
    {
        AvailableUpdate update = Update();
        byte[] signature = Convert.FromBase64String(update.Signature);
        signature[7] ^= 1;
        _source.Result = update with { Signature = Convert.ToBase64String(signature) };
        using Updater updater = Create();

        await updater.CheckAsync();

        Assert.Null(updater.Available);
    }

    [Fact]
    public async Task Without_the_release_key_the_updater_never_looks_for_updates()
    {
        _key = null;
        _source.Result = Update();
        using Updater updater = Create();

        updater.Start();
        await updater.CheckAsync();
        _time.Advance(Updater.FirstCheckAfter);
        _time.Advance(Updater.CheckEvery);

        Assert.Equal(0, _source.Calls);
        Assert.Equal(UpdateStage.None, updater.Stage);
    }

    // ---- installing ----

    [Fact]
    public async Task Installing_downloads_checks_the_hash_and_only_then_runs_the_installer()
    {
        _source.Result = Update();
        using Updater updater = Create();
        await updater.CheckAsync();

        await updater.InstallAsync();

        Assert.Equal(UpdateStage.Installing, updater.Stage);
        string installer = Assert.Single(_launched);
        Assert.StartsWith(_folder, installer);
        Assert.Equal(InstallerBytes, await File.ReadAllBytesAsync(installer, TestContext.Current.CancellationToken));
        Assert.Equal("/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /RELAUNCH=1", Updater.InstallerArguments);
    }

    [Fact]
    public async Task The_hash_is_compared_without_regard_to_case()
    {
        _source.Result = Update() with { Sha256 = Convert.ToHexString(SHA256.HashData(InstallerBytes)).ToLowerInvariant() };
        using Updater updater = Create();
        await updater.CheckAsync();

        await updater.InstallAsync();

        Assert.Single(_launched);
    }

    [Fact]
    public async Task A_wrong_hash_never_runs_the_installer_and_deletes_the_file()
    {
        _source.Result = Update(bytes: Encoding.ASCII.GetBytes("some other file"));
        using Updater updater = Create();
        await updater.CheckAsync();

        await updater.InstallAsync();

        Assert.Empty(_launched);
        Assert.Equal(UpdateStage.Failed, updater.Stage);
        Assert.Empty(Directory.GetFiles(_folder));
    }

    [Fact]
    public async Task After_a_failure_asking_again_retries()
    {
        _source.Result = Update();
        _downloads = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));
        using Updater updater = Create();
        await updater.CheckAsync();
        await updater.InstallAsync();
        Assert.Equal(UpdateStage.Failed, updater.Stage);
        Assert.Empty(_launched);

        _downloads = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(InstallerBytes) });
        using Updater retry = Create();
        await retry.CheckAsync();
        await retry.InstallAsync();

        Assert.Single(_launched);
    }

    [Fact]
    public async Task A_network_failure_while_downloading_fails_softly()
    {
        _source.Result = Update();
        _downloads = new FakeHandler(_ => throw new HttpRequestException("reset"));
        using Updater updater = Create();
        await updater.CheckAsync();

        await updater.InstallAsync();

        Assert.Equal(UpdateStage.Failed, updater.Stage);
        Assert.Empty(_launched);
    }

    [Fact]
    public async Task Installing_without_an_announced_update_does_nothing()
    {
        using Updater updater = Create();

        await updater.InstallAsync();

        Assert.Equal(UpdateStage.None, updater.Stage);
        Assert.Empty(_launched);
        Assert.Empty(_downloads.Requests);
    }

    [Fact]
    public async Task The_download_reports_progress_by_whole_percent()
    {
        _source.Result = Update();
        using Updater updater = Create();
        var stages = new List<UpdateStage>();
        updater.Changed += () => stages.Add(updater.Stage);
        await updater.CheckAsync();

        await updater.InstallAsync();

        Assert.Equal(UpdateStage.Available, stages[0]);
        Assert.Contains(UpdateStage.Downloading, stages);
        Assert.Equal(UpdateStage.Installing, stages[^1]);
        Assert.Equal(1, updater.Progress);
    }

    [Fact]
    public void Starting_removes_an_installer_left_by_an_earlier_update()
    {
        Directory.CreateDirectory(_folder);
        string leftover = Path.Combine(_folder, "Allstats-Setup-1.0.0.exe");
        File.WriteAllText(leftover, "old");
        using Updater updater = Create();

        updater.Start();

        Assert.False(File.Exists(leftover));
    }
}
