using Allstats.App.Formatting;
using Allstats.App.ViewModels;
using Allstats.Core.Alerts;
using Allstats.Core.Collection;
using Allstats.Core.Config;
using Allstats.Core.Overview;

namespace Allstats.Tests.App;

public class AlertsViewModelTests
{
    private sealed class Rig
    {
        public Rig(AllstatsSettings? settings = null)
        {
            H = new Harness(settings);
            Finance = new FinanceViewModel(new FakeQuery<FinanceOverview>(Samples.Finance()), H.Context);
            Ai = new AiViewModel(new FakeQuery<AiOverview>(Samples.Ai()), H.Context);
            Sites = new SitesViewModel(new FakeQuery<SitesOverview>(Samples.Sites()), H.Context);
            Health = new HealthViewModel(new FakeQuery<HealthOverview>(Samples.Health()), H.Context);
            Sink = new FakeAlertSink();
            Alerts = new AlertsViewModel(Finance, Ai, Sites, Health, H.Hub, H.Settings, H.Time, [], Sink, H.Navigation);
            Overview = new OverviewViewModel(Finance, Ai, Sites, Health, Alerts, H.Navigation);
        }

        public Harness H { get; }

        public FinanceViewModel Finance { get; }

        public AiViewModel Ai { get; }

        public SitesViewModel Sites { get; }

        public HealthViewModel Health { get; }

        public FakeAlertSink Sink { get; }

        public AlertsViewModel Alerts { get; }

        public OverviewViewModel Overview { get; }

        /// <summary>Tells the hub that a source is up to date (an area counts as active once its source reported).</summary>
        public void SourceOk(string sourceId, DateTimeOffset? last = null) =>
            H.Control.Raise(new SourceStatus(sourceId, SourceState.Ok, last ?? H.Time.GetUtcNow(), null, null, null, 0));

        public Task ReadAll() => Task.WhenAll(Finance.RefreshAsync(), Ai.RefreshAsync(), Sites.RefreshAsync(), Health.RefreshAsync());
    }

    // ---- the strip ----

    [Fact]
    public async Task The_strip_has_one_cell_per_area_with_its_main_figure()
    {
        var rig = new Rig();
        await rig.ReadAll();

        Assert.Equal(["Finanças", "IA", "Sites", "Saúde"], rig.Overview.Areas.Select(a => a.Title));
        Assert.All(rig.Overview.Areas, a => Assert.NotEqual(PtBr.Missing, a.CardHeadline));
    }

    [Fact]
    public async Task The_strip_masks_money_and_health_while_values_are_hidden()
    {
        var rig = new Rig();
        await rig.ReadAll();
        string finance = rig.Finance.CardHeadline;
        string health = rig.Health.CardHeadline;

        await rig.H.Display.SetAsync(true);

        Assert.Equal(PtBr.Mask, rig.Finance.CardHeadline);
        Assert.Equal(PtBr.Mask, rig.Health.CardHeadline);
        Assert.NotEqual(PtBr.Mask, rig.Ai.CardHeadline);
        Assert.NotEqual(PtBr.Mask, rig.Sites.CardHeadline);

        await rig.H.Display.SetAsync(false);
        Assert.Equal(finance, rig.Finance.CardHeadline);
        Assert.Equal(health, rig.Health.CardHeadline);
    }

    [Fact]
    public async Task A_cell_opens_its_area()
    {
        var rig = new Rig();
        await rig.ReadAll();

        rig.Overview.OpenCommand.Execute(rig.Sites);

        Assert.Equal(AppPage.Sites, rig.H.Navigation.Current);
    }

    [Fact]
    public async Task The_strip_ends_with_sleep_which_opens_Health()
    {
        var rig = new Rig();
        await rig.ReadAll();

        Assert.Equal(5, rig.Overview.Strip.Count);
        Assert.Same(rig.Health.Sleep, rig.Overview.Strip[^1]);

        rig.Overview.OpenCommand.Execute(rig.Health.Sleep);

        Assert.Equal(AppPage.Health, rig.H.Navigation.Current);
    }

    // ---- the list ----

    [Fact]
    public async Task Before_any_source_reports_there_is_no_alert()
    {
        var rig = new Rig();

        await rig.ReadAll();

        Assert.Empty(rig.Alerts.Items);
        Assert.True(rig.Alerts.HasNoAlerts);
        Assert.Equal("Alertas", rig.Alerts.Summary);
        Assert.Empty(rig.Sink.Notifications);
    }

    [Fact]
    public async Task Active_sources_show_their_alerts_with_the_area_to_open()
    {
        var rig = new Rig();
        await rig.ReadAll();

        rig.SourceOk(SourceIds.Finance);
        rig.SourceOk(SourceIds.SitesUptime);

        Assert.Equal(3, rig.Alerts.Count);
        Assert.Equal("Alertas (3)", rig.Alerts.Summary);
        Assert.True(rig.Alerts.HasAlerts);
        Assert.Equal(AlertKind.SiteDown, rig.Alerts.Items[0].Alert.Kind);
        Assert.Equal(Tone.Bad, rig.Alerts.Items[0].Tone);
        Assert.Contains(rig.Alerts.Items, i => i.Alert.Kind == AlertKind.BillDue && i.Page == AppPage.Finance && i.OpenText == "Abrir Finanças");
        Assert.Contains(rig.Alerts.Items, i => i.Alert.Kind == AlertKind.CertificateExpiring && i.Tone == Tone.Warning);
        Assert.Equal(3, rig.Sink.Count);
    }

    [Fact]
    public async Task The_open_button_goes_to_the_area_tab()
    {
        var rig = new Rig();
        await rig.ReadAll();
        rig.SourceOk(SourceIds.Finance);

        rig.Alerts.OpenCommand.Execute(rig.Alerts.Items.Single());

        Assert.Equal(AppPage.Finance, rig.H.Navigation.Current);
    }

    [Fact]
    public async Task A_source_that_is_off_shows_no_alert()
    {
        var rig = new Rig();
        await rig.ReadAll();
        rig.SourceOk(SourceIds.Finance);
        Assert.Single(rig.Alerts.Items);

        await rig.H.Settings.SaveAsync(rig.H.Settings.Current.WithSource(SourceIds.Finance, new SourceSettings { Enabled = false }), TestContext.Current.CancellationToken);
        rig.H.Settings.Reload();

        Assert.Empty(rig.Alerts.Items);
        Assert.Equal(0, rig.Sink.Count);
    }

    [Fact]
    public async Task The_list_never_shows_a_value_in_money_or_health()
    {
        var rig = new Rig();
        await rig.ReadAll();
        rig.SourceOk(SourceIds.Finance);
        rig.SourceOk(SourceIds.SitesUptime);
        rig.SourceOk(SourceIds.Ai);

        string text = string.Join(' ', rig.Alerts.Items.Select(i => i.Title + " " + i.Detail));

        Assert.DoesNotContain("R$", text);
        Assert.DoesNotContain("450", text);
        Assert.DoesNotContain("Loja Exemplo", text);
    }

    [Fact]
    public async Task The_explanation_stays_hidden_until_asked_and_survives_a_new_evaluation()
    {
        var rig = new Rig();
        await rig.ReadAll();
        rig.SourceOk(SourceIds.Finance);
        rig.SourceOk(SourceIds.SitesUptime);

        AlertItem bill = rig.Alerts.Items.Single(i => i.Alert.Kind == AlertKind.BillDue);
        Assert.True(bill.HasExplanation);
        Assert.StartsWith("Por que o aviso:", bill.Explanation, StringComparison.Ordinal);
        Assert.False(bill.IsExpanded);
        Assert.Equal("Ver detalhes", bill.ToggleText);

        rig.Alerts.ToggleDetailsCommand.Execute(bill);
        Assert.True(bill.IsExpanded);
        Assert.Equal("Ocultar detalhes", bill.ToggleText);

        rig.H.Time.Advance(TimeSpan.FromMinutes(1));
        rig.SourceOk(SourceIds.Ai);
        Assert.True(rig.Alerts.Items.Single(i => i.Alert.Kind == AlertKind.BillDue).IsExpanded);
        Assert.All(rig.Alerts.Items.Where(i => i.Alert.Kind != AlertKind.BillDue), i => Assert.False(i.IsExpanded));

        rig.Alerts.ToggleDetailsCommand.Execute(rig.Alerts.Items.Single(i => i.Alert.Kind == AlertKind.BillDue));
        rig.SourceOk(SourceIds.Ai);
        Assert.False(rig.Alerts.Items.Single(i => i.Alert.Kind == AlertKind.BillDue).IsExpanded);
    }

    [Fact]
    public async Task The_explanation_never_shows_a_value_in_money()
    {
        var rig = new Rig();
        await rig.ReadAll();
        rig.SourceOk(SourceIds.Finance);
        rig.SourceOk(SourceIds.SitesUptime);
        rig.SourceOk(SourceIds.Ai);

        string text = string.Join(' ', rig.Alerts.Items.Select(i => i.Explanation));

        Assert.DoesNotContain("R$", text);
        Assert.DoesNotContain("450", text);
        Assert.DoesNotContain("Loja Exemplo", text);
    }

    [Fact]
    public async Task A_google_login_that_expired_shows_in_the_list()
    {
        var rig = new Rig();
        await rig.ReadAll();

        rig.H.Control.Raise(new SourceStatus(SourceIds.Health, SourceState.Error, null, null, CollectorErrorKind.Unauthorized, "entre de novo", 1));

        AlertItem item = Assert.Single(rig.Alerts.Items);
        Assert.Equal(AlertKind.GoogleSignIn, item.Alert.Kind);
        Assert.Equal(AppPage.Health, item.Page);
    }

    [Fact]
    public async Task Changing_a_threshold_updates_the_list()
    {
        var rig = new Rig();
        await rig.ReadAll();
        rig.SourceOk(SourceIds.Finance);
        Assert.Single(rig.Alerts.Items);

        await rig.H.Settings.SaveAsync(rig.H.Settings.Current with { Alerts = new AlertSettings { BillDueDays = 1 } }, TestContext.Current.CancellationToken);
        rig.H.Settings.Reload();

        Assert.Empty(rig.Alerts.Items);
    }

    // ---- demonstration mode ----

    [Fact]
    public async Task Demonstration_mode_shows_alerts_without_any_collector_but_never_notifies()
    {
        var rig = new Rig(new AllstatsSettings { DemoMode = true });

        await rig.ReadAll();

        Assert.NotEmpty(rig.Alerts.Items);
        Assert.Equal(rig.Alerts.Count, rig.Sink.Count);
        Assert.Empty(rig.Sink.Notifications);
    }

    // ---- notifications ----

    [Fact]
    public async Task A_new_alert_pops_one_notification_with_generic_text()
    {
        var rig = new Rig();
        await rig.ReadAll();

        rig.SourceOk(SourceIds.Finance);

        (string title, string text) = Assert.Single(rig.Sink.Notifications);
        Assert.Equal("Allstats", title);
        Assert.Equal("Uma fatura vence em breve.", text);
        Assert.DoesNotMatch(@"\d", text);
        Assert.DoesNotContain("Banco Exemplo", text);
    }

    [Fact]
    public async Task Alerts_that_arrive_together_make_one_notification_with_only_a_count()
    {
        var rig = new Rig();
        await rig.ReadAll();

        rig.SourceOk(SourceIds.SitesUptime);

        (_, string text) = Assert.Single(rig.Sink.Notifications);
        Assert.Equal("2 alertas novos. Abra o Allstats para ver.", text);
        Assert.DoesNotContain("Site", text);
    }

    [Fact]
    public async Task The_same_alert_does_not_notify_again_on_every_refresh()
    {
        var rig = new Rig();
        await rig.ReadAll();
        rig.SourceOk(SourceIds.SitesUptime);
        int first = rig.Sink.Notifications.Count;
        Assert.True(first > 0);

        await rig.ReadAll();
        await rig.ReadAll();
        rig.SourceOk(SourceIds.SitesUptime);
        rig.H.Time.Advance(TimeSpan.FromMinutes(1));
        await rig.ReadAll();

        Assert.Equal(first, rig.Sink.Notifications.Count);
    }

    [Fact]
    public async Task An_alert_that_clears_and_returns_notifies_again()
    {
        var rig = new Rig();
        var sites = new FakeQuery<SitesOverview>(Samples.Sites());
        var siteVm = new SitesViewModel(sites, rig.H.Context);
        var alerts = new AlertsViewModel(rig.Finance, rig.Ai, siteVm, rig.Health, rig.H.Hub, rig.H.Settings, rig.H.Time, [], rig.Sink, rig.H.Navigation);
        await siteVm.RefreshAsync();
        rig.SourceOk(SourceIds.SitesUptime);
        int afterFirst = rig.Sink.Notifications.Count;

        SitesOverview up = Samples.Sites() with { Sites = [Samples.Sites().Sites[0] with { CertificateDaysLeft = 40 }] };
        sites.Value = up;
        await siteVm.RefreshAsync();
        Assert.Empty(alerts.Items);

        sites.Value = Samples.Sites();
        await siteVm.RefreshAsync();

        Assert.True(rig.Sink.Notifications.Count > afterFirst);
    }

    [Fact]
    public void Several_new_alerts_make_one_notification_with_only_a_count()
    {
        AppAlert a = new("a", AlertKind.SiteDown, AlertArea.Sites, AlertSeverity.Critical, "t", "d", "Um site está fora do ar.");
        AppAlert b = a with { Key = "b" };

        Assert.Equal("Um site está fora do ar.", AlertsViewModel.NotificationText([a]));
        Assert.Equal("2 alertas novos. Abra o Allstats para ver.", AlertsViewModel.NotificationText([a, b]));
    }

    [Fact]
    public async Task Switching_notifications_off_silences_them_but_keeps_the_list_and_the_tray_count()
    {
        var rig = new Rig(new AllstatsSettings { Alerts = new AlertSettings { NotificationsEnabled = false } });
        await rig.ReadAll();

        rig.SourceOk(SourceIds.SitesUptime);

        Assert.Empty(rig.Sink.Notifications);
        Assert.NotEmpty(rig.Alerts.Items);
        Assert.Equal(rig.Alerts.Count, rig.Sink.Count);
    }

    [Fact]
    public async Task Switching_notifications_on_later_does_not_dump_the_old_alerts()
    {
        var rig = new Rig(new AllstatsSettings { Alerts = new AlertSettings { NotificationsEnabled = false } });
        await rig.ReadAll();
        rig.SourceOk(SourceIds.SitesUptime);

        await rig.H.Settings.SaveAsync(rig.H.Settings.Current with { Alerts = new AlertSettings { NotificationsEnabled = true } }, TestContext.Current.CancellationToken);
        rig.H.Settings.Reload();
        await rig.ReadAll();

        Assert.Empty(rig.Sink.Notifications);
    }

    [Fact]
    public async Task Leaving_demonstration_mode_notifies_the_real_alerts_again()
    {
        var rig = new Rig(new AllstatsSettings { DemoMode = true });
        await rig.ReadAll();

        await rig.H.Settings.SaveAsync(rig.H.Settings.Current with { DemoMode = false }, TestContext.Current.CancellationToken);
        rig.H.Settings.Reload();
        rig.SourceOk(SourceIds.SitesUptime);

        Assert.NotEmpty(rig.Sink.Notifications);
    }

    // ---- the setting ----

    [Fact]
    public async Task The_notifications_option_in_settings_is_saved_at_once()
    {
        var rig = new Rig();
        var page = new SettingsViewModel(rig.H.Settings, rig.H.Secrets, new FakeStartup(), rig.H.Display, new FakeHealthAccount(), new FakeStravaAccount(), rig.H.Control, rig.H.RemoteSignOut);
        Assert.True(page.NotificationsEnabled);

        page.NotificationsEnabled = false;
        await Task.Delay(50, TestContext.Current.CancellationToken);

        Assert.False(rig.H.Settings.Current.Alerts.NotificationsEnabled);
    }

    [Fact]
    public async Task Saving_the_settings_page_keeps_the_alert_thresholds()
    {
        var rig = new Rig(new AllstatsSettings { Alerts = new AlertSettings { BillDueDays = 5, NotificationsEnabled = false } });
        var page = new SettingsViewModel(rig.H.Settings, rig.H.Secrets, new FakeStartup(), rig.H.Display, new FakeHealthAccount(), new FakeStravaAccount(), rig.H.Control, rig.H.RemoteSignOut);

        await page.SaveCommand.ExecuteAsync(null);

        Assert.Equal(5, rig.H.Settings.Current.Alerts.BillDueDays);
        Assert.False(rig.H.Settings.Current.Alerts.NotificationsEnabled);
    }
}
