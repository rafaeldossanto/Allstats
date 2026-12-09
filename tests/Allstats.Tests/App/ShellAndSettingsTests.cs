using Allstats.App.Infrastructure;
using Allstats.App.ViewModels;
using Allstats.Core.Collection;
using Allstats.Core.Config;
using Allstats.Core.Overview;

namespace Allstats.Tests.App;

public class ShellViewModelTests
{
    private sealed class Rig
    {
        public Rig(AllstatsSettings? settings = null, bool mongoConfigured = true)
        {
            H = new Harness(settings);
            if (mongoConfigured)
            {
                H.Environment.Set("ALLSTATS_MONGO_URI", "mongodb://fake");
            }

            Connector = new FakeConnector();
            Clipboard = new FakeClipboard();
            Finance = new FakeQuery<FinanceOverview>(Samples.Finance());
            Ai = new FakeQuery<AiOverview>(Samples.Ai());
            var finance = new FinanceViewModel(Finance, H.Context);
            var ai = new AiViewModel(Ai, H.Context);
            var sites = new SitesViewModel(new FakeQuery<SitesOverview>(Samples.Sites()), H.Context);
            var health = new HealthViewModel(new FakeQuery<HealthOverview>(Samples.Health()), H.Context);
            Sink = new FakeAlertSink();
            Alerts = new AlertsViewModel(finance, ai, sites, health, H.Hub, H.Settings, H.Time, [], Sink, H.Navigation);
            SettingsPage = new SettingsViewModel(H.Settings, H.Secrets, new FakeStartup(), H.Display, new FakeHealthAccount(), new FakeStravaAccount(), H.Control, H.RemoteSignOut);
            Shell = new ShellViewModel(
                H.Settings, H.Secrets, Connector, H.Control, H.Hub, new SyncDispatcher(), H.Time, Clipboard, H.Navigation, H.Display,
                new OverviewViewModel(finance, ai, sites, health, Alerts, H.Navigation), finance, ai, sites, health, SettingsPage);
        }

        public Harness H { get; }

        public FakeAlertSink Sink { get; }

        public AlertsViewModel Alerts { get; }

        public FakeConnector Connector { get; }

        public FakeClipboard Clipboard { get; }

        public FakeQuery<FinanceOverview> Finance { get; }

        public FakeQuery<AiOverview> Ai { get; }

        public SettingsViewModel SettingsPage { get; }

        public ShellViewModel Shell { get; }
    }

    [Fact]
    public void It_starts_in_the_connecting_phase() =>
        Assert.Equal(AppPhase.Connecting, new Rig().Shell.Phase);

    [Fact]
    public async Task Without_a_connection_string_it_shows_first_steps()
    {
        var rig = new Rig(mongoConfigured: false);
        await rig.Shell.StartAsync();
        Assert.Equal(AppPhase.FirstSteps, rig.Shell.Phase);
        Assert.Empty(rig.Connector.Calls);
    }

    [Fact]
    public async Task Pasting_a_connection_string_stores_it_in_the_vault_and_connects()
    {
        var rig = new Rig(mongoConfigured: false);
        await rig.Shell.StartAsync();

        rig.Shell.ConnectionString = "mongodb://" + "user:pass" + "@127.0.0.1:27017/";
        rig.Shell.StartInDemo = true;
        await rig.Shell.SaveConnectionCommand.ExecuteAsync(null);

        Assert.Equal(string.Empty, rig.Shell.ConnectionString);
        Assert.Equal(SecretSource.Vault, rig.H.Secrets.GetSource(SecretKey.MongoConnectionString));
        Assert.True(rig.H.Settings.Current.DemoMode);
        Assert.Equal(AppPhase.Ready, rig.Shell.Phase);
        Assert.Equal([true], rig.Connector.Calls);
    }

    [Fact]
    public async Task A_malformed_connection_string_is_refused_without_echoing_it()
    {
        var rig = new Rig(mongoConfigured: false);
        await rig.Shell.StartAsync();

        rig.Shell.ConnectionString = "not-a-uri-secret";
        await rig.Shell.SaveConnectionCommand.ExecuteAsync(null);

        Assert.Equal(AppPhase.FirstSteps, rig.Shell.Phase);
        Assert.DoesNotContain("secret", rig.Shell.FirstStepsError);
        Assert.False(rig.H.Secrets.IsConfigured(SecretKey.MongoConnectionString));
    }

    [Fact]
    public async Task Connected_starts_the_scheduler_and_loads_every_area()
    {
        var rig = new Rig();
        await rig.Shell.StartAsync();

        Assert.Equal(AppPhase.Ready, rig.Shell.Phase);
        Assert.False(rig.Shell.IsMongoDown);
        Assert.True(rig.H.Control.Started);
        Assert.Equal(1, rig.Finance.Calls);
        Assert.Equal(1, rig.Ai.Calls);
    }

    [Fact]
    public async Task An_unreachable_database_keeps_the_pages_and_shows_the_strip_until_retry_works()
    {
        var rig = new Rig();
        rig.Connector.Outcome = ConnectionOutcome.Unreachable;
        await rig.Shell.StartAsync();

        Assert.Equal(AppPhase.Ready, rig.Shell.Phase);
        Assert.True(rig.Shell.IsMongoDown);
        Assert.Equal(0, rig.Finance.Calls);

        rig.Connector.Outcome = ConnectionOutcome.Connected;
        await rig.Shell.ConnectCommand.ExecuteAsync(null);

        Assert.False(rig.Shell.IsMongoDown);
        Assert.Equal(1, rig.Finance.Calls);
    }

    [Fact]
    public async Task A_data_key_problem_blocks_the_app()
    {
        var rig = new Rig();
        rig.Connector.Outcome = ConnectionOutcome.DataKeyProblem;
        await rig.Shell.StartAsync();
        Assert.Equal(AppPhase.DataKeyBlocked, rig.Shell.Phase);
        Assert.False(rig.H.Control.Started);
    }

    [Fact]
    public async Task The_sixty_second_tick_rereads_the_areas()
    {
        var rig = new Rig();
        await rig.Shell.StartAsync();

        rig.H.Time.Advance(ShellViewModel.RefreshPeriod);
        await Task.Delay(50, TestContext.Current.CancellationToken);

        Assert.True(rig.Finance.Calls >= 2);
    }

    [Fact]
    public async Task Turning_demo_mode_on_reconnects_to_the_demo_database()
    {
        var rig = new Rig();
        await rig.Shell.StartAsync();

        await rig.H.Settings.SaveAsync(rig.H.Settings.Current with { DemoMode = true }, TestContext.Current.CancellationToken);
        await Task.Delay(50, TestContext.Current.CancellationToken);

        Assert.Equal([false, true], rig.Connector.Calls);
    }

    [Fact]
    public async Task Saving_a_non_mongo_secret_wakes_the_sources_and_the_mongo_one_reconnects()
    {
        var rig = new Rig();
        await rig.Shell.StartAsync();

        SecretFieldViewModel cloudflare = rig.SettingsPage.Secrets.Single(s => s.Key == SecretKey.CloudflareApiToken);
        cloudflare.NewValue = "token-value";
        cloudflare.SaveCommand.Execute(null);
        Assert.Contains((string?)null, rig.H.Control.Refreshed);

        SecretFieldViewModel mongo = rig.SettingsPage.Secrets.Single(s => s.Key == SecretKey.MongoConnectionString);
        mongo.NewValue = "mongodb://other";
        mongo.SaveCommand.Execute(null);
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.Equal(2, rig.Connector.Calls.Count);
    }

    [Fact]
    public async Task Selecting_a_nav_item_changes_the_page_and_back()
    {
        var rig = new Rig();
        await rig.Shell.StartAsync();

        rig.Shell.SelectedNav = rig.Shell.NavItems.Single(n => n.Page == AppPage.Ai);
        Assert.Equal(AppPage.Ai, rig.H.Navigation.Current);
        Assert.IsType<AiViewModel>(rig.Shell.CurrentContent);

        rig.H.Navigation.GoTo(AppPage.Settings);
        Assert.Equal(AppPage.Settings, rig.Shell.SelectedNav.Page);
        Assert.IsType<SettingsViewModel>(rig.Shell.CurrentContent);
    }

    [Fact]
    public void The_overview_greets_by_the_time_of_day_and_other_pages_say_what_they_hold()
    {
        var rig = new Rig(); // 15:00 local

        Assert.Equal("Boa tarde. Tudo o que importa hoje, num lugar só.", rig.Shell.PageSubtitle);

        rig.Shell.SelectedNav = rig.Shell.NavItems.Single(n => n.Page == AppPage.Health);
        Assert.Equal("Sono, atividade e treinos, do Google e do Strava.", rig.Shell.PageSubtitle);
        Assert.All(rig.Shell.NavItems, n => Assert.False(string.IsNullOrEmpty(n.Subtitle)));
    }

    [Theory]
    [InlineData(5, "Bom dia.")]
    [InlineData(11, "Bom dia.")]
    [InlineData(12, "Boa tarde.")]
    [InlineData(17, "Boa tarde.")]
    [InlineData(18, "Boa noite.")]
    [InlineData(0, "Boa noite.")]
    [InlineData(4, "Boa noite.")]
    public void The_greeting_follows_the_hour(int hour, string greeting) => Assert.Equal(greeting, ShellViewModel.Greeting(hour));

    [Fact]
    public void Copy_puts_the_compose_command_on_the_clipboard()
    {
        var rig = new Rig();
        rig.Shell.CopyComposeCommandCommand.Execute(null);
        Assert.Equal("docker compose up -d --wait", rig.Clipboard.Text);
    }
}

public class SettingsViewModelTests
{
    private static SettingsViewModel Create(Harness h, FakeStartup? startup = null, FakeHealthAccount? health = null, FakeStravaAccount? strava = null) =>
        new(h.Settings, h.Secrets, startup ?? new FakeStartup(), h.Display, health ?? new FakeHealthAccount(), strava ?? new FakeStravaAccount(), h.Control, h.RemoteSignOut);

    [Fact]
    public async Task Signing_in_with_strava_updates_the_state_and_refreshes_only_strava()
    {
        var h = new Harness();
        var account = new FakeStravaAccount();
        SettingsViewModel vm = Create(h, strava: account);
        Assert.False(vm.StravaSignedIn);

        await vm.SignInStravaCommand.ExecuteAsync(null);

        Assert.Equal(1, account.SignIns);
        Assert.Equal(WorkMark.Done, vm.StravaMark);
        Assert.True(vm.StravaSignedIn);
        Assert.False(vm.StravaMessageIsError);
        Assert.Equal([SourceIds.Strava], h.Control.Refreshed);
        Assert.False(vm.SignInStravaCommand.CanExecute(null));
        Assert.True(vm.SignOutStravaCommand.CanExecute(null));
        Assert.False(vm.HealthSignedIn); // the Google login is a separate thing
    }

    [Fact]
    public async Task A_failed_strava_login_shows_the_safe_message_and_refreshes_nothing()
    {
        var h = new Harness();
        var account = new FakeStravaAccount { Result = new(false, "Faltou a permissão de ler as atividades.") };
        SettingsViewModel vm = Create(h, strava: account);

        await vm.SignInStravaCommand.ExecuteAsync(null);

        Assert.False(vm.StravaSignedIn);
        Assert.True(vm.StravaMessageIsError);
        Assert.Equal("Faltou a permissão de ler as atividades.", vm.StravaMessage);
        Assert.Equal(WorkMark.None, vm.StravaMark);
        Assert.Empty(h.Control.Refreshed);
    }

    [Fact]
    public async Task Signing_out_of_strava_forgets_the_login()
    {
        var h = new Harness();
        var account = new FakeStravaAccount { IsSignedIn = true };
        SettingsViewModel vm = Create(h, strava: account);
        Assert.True(vm.StravaSignedIn);

        await vm.SignOutStravaCommand.ExecuteAsync(null);

        Assert.Equal(1, account.SignOuts);
        Assert.False(vm.StravaSignedIn);
        Assert.Equal([SourceIds.Strava], h.Control.Refreshed);
    }

    [Fact]
    public async Task Signing_in_with_google_updates_the_state_and_refreshes_only_health()
    {
        var h = new Harness();
        var account = new FakeHealthAccount();
        SettingsViewModel vm = Create(h, health: account);
        Assert.False(vm.HealthSignedIn);
        var marks = new List<WorkMark>();
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SettingsViewModel.HealthMark))
            {
                marks.Add(vm.HealthMark);
            }
        };

        await vm.SignInGoogleCommand.ExecuteAsync(null);

        Assert.Equal([WorkMark.Working, WorkMark.Done], marks);
        Assert.True(vm.HealthSignedIn);
        Assert.False(vm.HealthMessageIsError);
        Assert.Equal([SourceIds.Health], h.Control.Refreshed);
        Assert.False(vm.SignInGoogleCommand.CanExecute(null));
        Assert.True(vm.SignOutGoogleCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_failed_google_login_shows_the_safe_message_and_refreshes_nothing()
    {
        var h = new Harness();
        var account = new FakeHealthAccount { Result = new(false, "O login com o Google foi cancelado.") };
        SettingsViewModel vm = Create(h, health: account);

        await vm.SignInGoogleCommand.ExecuteAsync(null);

        Assert.False(vm.HealthSignedIn);
        Assert.True(vm.HealthMessageIsError);
        Assert.Equal("O login com o Google foi cancelado.", vm.HealthMessage);
        Assert.Equal(WorkMark.None, vm.HealthMark);
        Assert.Empty(h.Control.Refreshed);
        Assert.True(vm.SignInGoogleCommand.CanExecute(null));
    }

    [Fact]
    public async Task Signing_out_of_google_forgets_the_login_and_wakes_the_health_source()
    {
        var h = new Harness();
        var account = new FakeHealthAccount { IsSignedIn = true };
        SettingsViewModel vm = Create(h, health: account);
        Assert.True(vm.HealthSignedIn);

        await vm.SignOutGoogleCommand.ExecuteAsync(null);

        Assert.Equal(1, account.SignOuts);
        Assert.False(vm.HealthSignedIn);
        Assert.Equal([SourceIds.Health], h.Control.Refreshed);
        Assert.Empty(h.SignOutRequests.Requested); // local collection: the server is not asked
        Assert.False(vm.HealthMessageIsError);
        Assert.Contains("o acesso foi revogado", vm.HealthMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_local_sign_out_the_provider_did_not_confirm_says_where_to_remove_the_access()
    {
        var h = new Harness();
        var account = new FakeHealthAccount { IsSignedIn = true, Revokes = false };
        SettingsViewModel vm = Create(h, health: account);

        await vm.SignOutGoogleCommand.ExecuteAsync(null);

        Assert.False(vm.HealthSignedIn);
        Assert.True(vm.HealthMessageIsError);
        Assert.Contains("não confirmou a revogação", vm.HealthMessage, StringComparison.Ordinal);
        Assert.Contains("myaccount.google.com/connections", vm.HealthMessage, StringComparison.Ordinal);
    }

    private static Harness RemoteHarness() =>
        new(new AllstatsSettings { Collection = new CollectionSettings { Mode = CollectionMode.Remote } });

    [Fact]
    public async Task In_remote_mode_the_server_signs_out_of_google_first_and_the_message_waits_for_its_answer()
    {
        Harness h = RemoteHarness();
        var account = new FakeHealthAccount { IsSignedIn = true, Revokes = false }; // the PC's copy was already dead
        SettingsViewModel vm = Create(h, health: account);

        await vm.SignOutGoogleCommand.ExecuteAsync(null);

        Assert.Equal([SourceIds.Health], h.SignOutRequests.Requested);
        Assert.Equal(1, account.SignOuts);
        Assert.False(vm.HealthSignedIn);
        Assert.False(vm.HealthMessageIsError);
        Assert.Contains("no servidor e neste PC", vm.HealthMessage, StringComparison.Ordinal);
        Assert.Equal(WorkMark.None, vm.HealthMark);
    }

    [Fact]
    public async Task In_remote_mode_a_server_that_could_not_delete_the_strava_login_is_an_error_with_the_way_out()
    {
        Harness h = RemoteHarness();
        h.SignOutRequests.Answer = SignOutOutcome.Failed;
        var account = new FakeStravaAccount { IsSignedIn = true, Revokes = false };
        SettingsViewModel vm = Create(h, strava: account);

        await vm.SignOutStravaCommand.ExecuteAsync(null);

        Assert.Equal([SourceIds.Strava], h.SignOutRequests.Requested);
        Assert.True(vm.StravaMessageIsError);
        Assert.Contains("não conseguiu apagar", vm.StravaMessage, StringComparison.Ordinal);
        Assert.Contains("strava.com/settings/apps", vm.StravaMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task In_remote_mode_a_server_that_never_answers_ends_the_wait_and_still_forgets_the_pc_copy()
    {
        Harness h = RemoteHarness();
        h.SignOutRequests.Answer = null;
        var account = new FakeHealthAccount { IsSignedIn = true, Revokes = false };
        SettingsViewModel vm = Create(h, health: account);

        Task signingOut = vm.SignOutGoogleCommand.ExecuteAsync(null);
        Assert.False(signingOut.IsCompleted);
        Assert.Equal(WorkMark.Working, vm.HealthMark);
        h.Time.Advance(RemoteSignOut.Timeout + RemoteSignOut.PollInterval);
        await signingOut;

        Assert.Equal(1, account.SignOuts);
        Assert.True(vm.HealthMessageIsError);
        Assert.Contains("não respondeu a tempo", vm.HealthMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task In_remote_mode_an_unreachable_server_database_is_reported_and_the_pc_copy_is_forgotten()
    {
        Harness h = RemoteHarness();
        h.SignOutRequests.Failure = new TimeoutException();
        var account = new FakeHealthAccount { IsSignedIn = true };
        SettingsViewModel vm = Create(h, health: account);

        await vm.SignOutGoogleCommand.ExecuteAsync(null);

        Assert.Equal(1, account.SignOuts);
        Assert.False(vm.HealthMessageIsError); // the PC's revocation was confirmed: the shared grant is gone
        Assert.Contains("Não foi possível falar com o banco do servidor", vm.HealthMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void The_health_loopback_port_must_be_empty_or_a_valid_unprivileged_port()
    {
        SettingsViewModel vm = Create(new Harness());

        vm.HealthLoopbackPort = "80";
        vm.SaveCommand.Execute(null);
        Assert.True(vm.MessageIsError);

        vm.HealthLoopbackPort = "abc";
        vm.SaveCommand.Execute(null);
        Assert.True(vm.MessageIsError);
    }

    [Fact]
    public void Secrets_exclude_the_data_key_and_the_refresh_token()
    {
        SettingsViewModel vm = Create(new Harness());
        Assert.DoesNotContain(vm.Secrets, s => s.Key is SecretKey.DataKey or SecretKey.GoogleRefreshToken or SecretKey.StravaRefreshToken);
        Assert.Equal(8, vm.Secrets.Count);
        Assert.Contains(vm.Secrets, s => s.Key == SecretKey.StravaClientSecret);
    }

    [Fact]
    public void A_secret_shows_where_it_comes_from_and_never_its_value()
    {
        var h = new Harness();
        h.Environment.Set("PLUGGY_CLIENT_ID", "env-secret-value");
        h.Secrets.Set(SecretKey.CloudflareApiToken, "vault-secret-value");
        SettingsViewModel vm = Create(h);

        SecretFieldViewModel pluggy = vm.Secrets.Single(s => s.Key == SecretKey.PluggyClientId);
        SecretFieldViewModel cloudflare = vm.Secrets.Single(s => s.Key == SecretKey.CloudflareApiToken);
        SecretFieldViewModel google = vm.Secrets.Single(s => s.Key == SecretKey.GoogleClientId);

        Assert.Equal("configurado (variável de ambiente)", pluggy.StatusText);
        Assert.Equal("configurado (cofre)", cloudflare.StatusText);
        Assert.Equal("não configurado", google.StatusText);
        Assert.False(pluggy.CanRemove);
        Assert.True(cloudflare.CanRemove);
        Assert.Equal(string.Empty, cloudflare.NewValue);
        Assert.DoesNotContain("secret-value", cloudflare.StatusText + cloudflare.Message);
    }

    [Fact]
    public void Saving_clears_the_typed_value_and_removing_deletes_from_the_vault()
    {
        var h = new Harness();
        SecretFieldViewModel field = Create(h).Secrets.Single(s => s.Key == SecretKey.GoogleClientSecret);

        Assert.False(field.SaveCommand.CanExecute(null));
        field.NewValue = "  typed-value  ";
        Assert.True(field.SaveCommand.CanExecute(null));
        field.SaveCommand.Execute(null);

        Assert.Equal(string.Empty, field.NewValue);
        Assert.Equal("typed-value", h.Secrets.Get(SecretKey.GoogleClientSecret)!.Reveal());
        Assert.Equal("configurado (cofre)", field.StatusText);

        field.RemoveCommand.Execute(null);
        Assert.Null(h.Secrets.Get(SecretKey.GoogleClientSecret));
        Assert.Equal("não configurado", field.StatusText);
    }

    [Fact]
    public async Task Save_writes_sources_item_ids_and_sites()
    {
        var h = new Harness();
        SettingsViewModel vm = Create(h);

        vm.Sources.Single(s => s.Id == SourceIds.Health).Enabled = false;
        vm.Sources.Single(s => s.Id == SourceIds.Ai).IntervalMinutes = "2,5";
        vm.PluggyItemIds = "item-1\nitem-2, item-1";
        vm.AddSiteCommand.Execute(null);
        vm.Sites[0].Id = "meu-site";
        vm.Sites[0].Url = "https://meu-site.example.com";
        vm.Sites[0].ZoneId = "zone-1";
        await vm.SaveCommand.ExecuteAsync(null);

        Assert.False(vm.MessageIsError);
        AllstatsSettings saved = h.Settings.Current;
        Assert.False(saved.GetSource(SourceIds.Health).Enabled);
        Assert.Equal(TimeSpan.FromMinutes(2.5), saved.GetSource(SourceIds.Ai).Interval);
        Assert.Equal(["item-1", "item-2"], saved.Finance.PluggyItemIds);
        SiteSettings site = Assert.Single(saved.Sites);
        Assert.Equal("meu-site", site.Name);
        Assert.Equal("zone-1", site.CloudflareZoneId);
        Assert.Null(site.WebAnalyticsSiteTag);
    }

    [Theory]
    [InlineData("Id Inválido", "https://x.example.com")]
    [InlineData("ok", "ftp://x.example.com")]
    [InlineData("ok", "sem-esquema")]
    public async Task Invalid_sites_are_refused(string id, string url)
    {
        var h = new Harness();
        SettingsViewModel vm = Create(h);
        vm.AddSiteCommand.Execute(null);
        vm.Sites[0].Id = id;
        vm.Sites[0].Url = url;

        await vm.SaveCommand.ExecuteAsync(null);

        Assert.True(vm.MessageIsError);
        Assert.Empty(h.Settings.Current.Sites);
    }

    [Fact]
    public async Task A_bad_interval_is_refused()
    {
        var h = new Harness();
        SettingsViewModel vm = Create(h);
        vm.Sources[0].IntervalMinutes = "abc";
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.True(vm.MessageIsError);

        vm.Sources[0].IntervalMinutes = "0";
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.True(vm.MessageIsError);
    }

    [Fact]
    public async Task Toggles_apply_at_once()
    {
        var h = new Harness();
        var startup = new FakeStartup();
        SettingsViewModel vm = Create(h, startup);

        vm.StartWithWindows = true;
        vm.CloseToTray = false;
        vm.HideValues = true;
        await Task.Delay(30, TestContext.Current.CancellationToken);

        Assert.True(startup.IsOn);
        Assert.False(h.Settings.Current.CloseToTray);
        Assert.True(h.Settings.Current.HideValues);
        Assert.True(h.Display.HideValues);
    }
}
