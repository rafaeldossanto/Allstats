using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using Allstats.App.Infrastructure;
using Allstats.App.ViewModels;
using Allstats.Core.Config;
using Allstats.Core.Updates;
using Allstats.Tests.Updates;

namespace Allstats.Tests.App;

public sealed class UpdateViewModelTests : IDisposable
{
    private static readonly byte[] Bytes = Encoding.ASCII.GetBytes("pretend installer");

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "allstats-test-" + Guid.NewGuid().ToString("N"));
    private readonly Harness _h = new();
    private readonly FakeUpdateSource _source = new();
    private readonly List<string> _launched = [];

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private (Updater Updater, UpdateViewModel View) Create(HttpStatusCode download = HttpStatusCode.OK, byte[]? served = null)
    {
        var handler = new FakeHandler(_ => new HttpResponseMessage(download) { Content = new ByteArrayContent(served ?? Bytes) });
        var updater = new Updater(_source, new HttpClient(handler), _h.Settings, _h.Time, new Version(1, 0, 0), TestSigner.Key, _launched.Add, _folder);
        return (updater, new UpdateViewModel(updater, new SyncDispatcher()));
    }

    private static AvailableUpdate Update()
    {
        var version = new Version(1, 3, 0);
        string sha256 = Convert.ToHexString(SHA256.HashData(Bytes));
        return new AvailableUpdate(
            version,
            new Uri("https://github.com/example/allstats/releases/download/v1.3.0/Allstats-Setup.exe"),
            sha256,
            TestSigner.Sign(version, sha256));
    }

    [Fact]
    public void The_notice_is_hidden_until_a_newer_version_is_found()
    {
        (_, UpdateViewModel view) = Create();

        Assert.False(view.IsVisible);
        Assert.False(view.CanInstall);
        Assert.Equal(string.Empty, view.Text);
    }

    [Fact]
    public async Task A_new_version_shows_the_notice_with_the_update_button()
    {
        _source.Result = Update();
        (Updater updater, UpdateViewModel view) = Create();

        await updater.CheckAsync();

        Assert.True(view.IsVisible);
        Assert.True(view.CanInstall);
        Assert.Equal("Atualizar", view.ButtonText);
        Assert.Contains("1.3.0", view.Text);
        Assert.Empty(_launched);
    }

    [Fact]
    public async Task Clicking_update_downloads_and_runs_the_checked_installer()
    {
        _source.Result = Update();
        (Updater updater, UpdateViewModel view) = Create();
        await updater.CheckAsync();

        await view.InstallCommand.ExecuteAsync(null);

        Assert.Single(_launched);
        Assert.False(view.CanInstall);
        Assert.StartsWith("Instalando", view.Text);
    }

    [Fact]
    public async Task A_download_that_does_not_match_shows_the_failure_and_offers_to_try_again()
    {
        _source.Result = Update();
        (Updater updater, UpdateViewModel view) = Create(served: Encoding.ASCII.GetBytes("tampered"));
        await updater.CheckAsync();

        await view.InstallCommand.ExecuteAsync(null);

        Assert.Empty(_launched);
        Assert.True(view.IsVisible);
        Assert.True(view.CanInstall);
        Assert.Equal("Tentar de novo", view.ButtonText);
        Assert.Contains("Nada foi instalado", view.Text);
    }

    [Fact]
    public async Task The_failure_text_never_carries_an_address_or_a_hash()
    {
        _source.Result = Update();
        (Updater updater, UpdateViewModel view) = Create(download: HttpStatusCode.InternalServerError);
        await updater.CheckAsync();

        await view.InstallCommand.ExecuteAsync(null);

        Assert.DoesNotContain("github", view.Text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(_source.Result!.Sha256, view.Text);
    }

    [Theory]
    [InlineData("1.2.3", 1, 2, 3)]
    [InlineData("1.2.3+abcdef", 1, 2, 3)]
    [InlineData("1.2.3-rc1", 1, 2, 3)]
    [InlineData("1.2", 1, 2, 0)]
    [InlineData("garbage", 0, 0, 0)]
    [InlineData("", 0, 0, 0)]
    [InlineData(null, 0, 0, 0)]
    public void The_running_version_is_read_from_the_build_stamp(string? text, int major, int minor, int build)
    {
        Assert.Equal(new Version(major, minor, build), AppVersion.Parse(text));
    }

    [Fact]
    public void The_settings_page_saves_the_update_switch_at_once()
    {
        var page = new SettingsViewModel(_h.Settings, _h.Secrets, new FakeStartup(), _h.Display, new FakeHealthAccount(), new FakeStravaAccount(), _h.Control, _h.RemoteSignOut);
        Assert.True(page.UpdateCheckEnabled);

        page.UpdateCheckEnabled = false;

        Assert.False(_h.Settings.Current.Updates.CheckEnabled);
    }

    [Fact]
    public async Task Saving_the_settings_page_keeps_the_update_switch()
    {
        var h = new Harness(new AllstatsSettings { Updates = new UpdateSettings { CheckEnabled = false } });
        var page = new SettingsViewModel(h.Settings, h.Secrets, new FakeStartup(), h.Display, new FakeHealthAccount(), new FakeStravaAccount(), h.Control, h.RemoteSignOut);
        Assert.False(page.UpdateCheckEnabled);

        await page.SaveCommand.ExecuteAsync(null);

        Assert.False(h.Settings.Current.Updates.CheckEnabled);
    }
}
