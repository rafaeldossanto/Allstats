using Allstats.App.Formatting;
using Allstats.App.ViewModels;
using Allstats.Core.Collection;
using Allstats.Core.Config;
using Allstats.Core.Overview;

namespace Allstats.Tests.App;

public class AreaStatusTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 15, 0, 0, TimeSpan.Zero);

    private static SourceStatus Status(string id, SourceState state, DateTimeOffset? last = null, string? message = null) =>
        new(id, state, last, null, null, message, 0);

    private static AreaStatus Evaluate(string[] ids, AllstatsSettings settings, params SourceStatus[] statuses) =>
        AreaStatus.Evaluate(ids, statuses.ToDictionary(s => s.SourceId), settings, Now);

    [Fact]
    public void Demo_mode_wins() =>
        Assert.Equal(AreaStatusKind.Demo, Evaluate([SourceIds.Ai], new AllstatsSettings { DemoMode = true }).Kind);

    [Fact]
    public void No_collector_means_not_configured_with_a_shortcut()
    {
        AreaStatus status = Evaluate([SourceIds.Ai], new AllstatsSettings());
        Assert.Equal("não configurado", status.Text);
        Assert.True(status.OffersSettings);
    }

    [Fact]
    public void An_unauthorized_source_says_to_sign_in_again_and_offers_settings()
    {
        var failed = new SourceStatus(SourceIds.Health, SourceState.Error, Now.AddDays(-1), null, CollectorErrorKind.Unauthorized, "Entre de novo.", 1);

        AreaStatus status = Evaluate([SourceIds.Health], new AllstatsSettings(), failed);

        Assert.Equal(AreaStatusKind.Error, status.Kind);
        Assert.Equal("Entre de novo.", status.Text);
        Assert.True(status.OffersSettings);
    }

    [Fact]
    public void Ok_shows_the_age() =>
        Assert.Equal("atualizado há 5 min", Evaluate([SourceIds.Ai], new AllstatsSettings(), Status(SourceIds.Ai, SourceState.Ok, Now.AddMinutes(-5))).Text);

    [Fact]
    public void Running_error_and_disabled()
    {
        var settings = new AllstatsSettings();
        Assert.Equal("atualizando…", Evaluate([SourceIds.Ai], settings, Status(SourceIds.Ai, SourceState.Running)).Text);
        Assert.Equal("erro: Sem rede.", Evaluate([SourceIds.Ai], settings, Status(SourceIds.Ai, SourceState.Error, null, "Sem rede.")).Text);
        Assert.Equal("desligado", Evaluate([SourceIds.Ai], settings, Status(SourceIds.Ai, SourceState.Disabled)).Text);
    }

    [Fact]
    public void Several_sources_are_combined_by_priority()
    {
        string[] ids = [SourceIds.SitesAnalytics, SourceIds.SitesUptime];
        AreaStatus status = Evaluate(
            ids,
            new AllstatsSettings(),
            Status(SourceIds.SitesAnalytics, SourceState.Ok, Now.AddMinutes(-30)),
            Status(SourceIds.SitesUptime, SourceState.Error, null, "Falhou."));
        Assert.Equal(AreaStatusKind.Error, status.Kind);
    }
}

public class AreaViewModelTests
{
    [Fact]
    public async Task Finance_projects_money_and_the_card()
    {
        var h = new Harness();
        var vm = new FinanceViewModel(new FakeQuery<FinanceOverview>(Samples.Finance()), h.Context);

        await vm.RefreshAsync();

        Assert.True(vm.HasData);
        Assert.True(vm.IsLoaded);
        Assert.Equal("R$ 11.200,50", vm.NetWorthText);
        Assert.Equal("R$ 11.200,50", vm.CardHeadline);
        Assert.Equal("+20% vs. mês anterior", vm.SpendingDeltaText);
        Assert.Equal(Tone.Warning, vm.SpendingDeltaTone);
        Assert.Contains("vence 05/12 (em 3 dias)", vm.UpcomingBills[0].DueText);
        Assert.Equal("Sem categoria", vm.CategoryChart.Labels[1]);
        Assert.Single(vm.TopExpenses);
        Assert.Equal(6, vm.CardLines.Count);
        Assert.NotEmpty(vm.CardSpark);
    }

    [Fact]
    public async Task Hide_values_masks_money_and_restores_it()
    {
        var h = new Harness();
        var vm = new FinanceViewModel(new FakeQuery<FinanceOverview>(Samples.Finance()), h.Context);
        await vm.RefreshAsync();

        await h.Display.SetAsync(true);

        Assert.Equal(PtBr.Mask, vm.NetWorthText);
        Assert.Equal(PtBr.Mask, vm.CardHeadline);
        Assert.Equal(PtBr.Mask, vm.TopExpenses[0].AmountText);
        Assert.DoesNotContain("EXEMPLO", vm.TopExpenses[0].Description);
        Assert.True(h.Settings.Current.HideValues);

        await h.Display.SetAsync(false);
        Assert.Equal("R$ 11.200,50", vm.NetWorthText);
    }

    [Fact]
    public async Task Empty_finance_shows_the_empty_state()
    {
        var h = new Harness();
        var vm = new FinanceViewModel(new FakeQuery<FinanceOverview>(Samples.EmptyFinance()), h.Context);
        Assert.False(vm.ShowEmpty);

        await vm.RefreshAsync();

        Assert.False(vm.HasData);
        Assert.True(vm.ShowEmpty);
    }

    [Fact]
    public async Task Ai_meters_use_the_limit_colors()
    {
        Assert.Equal(Tone.Accent, AiViewModel.ToneFor(70));
        Assert.Equal(Tone.Warning, AiViewModel.ToneFor(70.1));
        Assert.Equal(Tone.Warning, AiViewModel.ToneFor(90));
        Assert.Equal(Tone.Bad, AiViewModel.ToneFor(90.1));

        var h = new Harness();
        var vm = new AiViewModel(new FakeQuery<AiOverview>(Samples.Ai()), h.Context);
        await vm.RefreshAsync();

        AiProviderBlock claude = vm.Providers[0];
        Assert.Equal("Claude", claude.Name);
        Assert.Equal("900 mil", claude.TokensTodayText);
        Assert.Equal(Tone.Warning, claude.FiveHour.Tone);
        Assert.Equal("reinicia em 2 h 30 min (17:30)", claude.FiveHour.ResetText);
        Assert.Equal("US$ 12,50", claude.CostPerMillionText);
        Assert.Equal("1,2 mi", vm.CardHeadline);
        Assert.Contains("Claude 75%", vm.CardLines[0].Value);
        Assert.Null(vm.Providers[1].FiveHour.Percent);
    }

    [Fact]
    public async Task Sites_count_up_down_and_warn_about_the_certificate()
    {
        var h = new Harness();
        var vm = new SitesViewModel(new FakeQuery<SitesOverview>(Samples.Sites()), h.Context);
        await vm.RefreshAsync();

        Assert.Equal(SiteState.Up, vm.Sites[0].State);
        Assert.Equal(SiteState.Down, vm.Sites[1].State);
        Assert.Equal(SiteState.Unknown, vm.Sites[2].State);
        Assert.Equal(Tone.Warning, vm.Sites[0].CertificateTone);
        Assert.Equal(Tone.Neutral, vm.Sites[1].CertificateTone);
        Assert.Equal("1 de 3", vm.CardHeadline);
        Assert.Equal("50", vm.CardLines[0].Value);
        Assert.Contains(vm.CardLines, l => l.Label == "Fora do ar" && l.Value == "Site B");
    }

    [Fact]
    public async Task Health_masks_numbers_and_compares_with_the_average()
    {
        var h = new Harness();
        var vm = new HealthViewModel(new FakeQuery<HealthOverview>(Samples.Health()), h.Context);
        await vm.RefreshAsync();

        Assert.Equal("8.432", vm.CardHeadline);
        Assert.Equal("7 h 32 min", vm.LastNightText);
        Assert.Equal("7.000 (+20%)", vm.CardLines[0].Value);
        Assert.Equal("7 h 32 min", vm.Sleep.CardHeadline);
        Assert.Equal("noite de 02/12", vm.Sleep.CardCaption);
        Assert.StartsWith("+", vm.Sleep.CardTrend, StringComparison.Ordinal);

        await h.Display.SetAsync(true);
        Assert.Equal(PtBr.Mask, vm.CardHeadline);
        Assert.Equal(PtBr.Mask, vm.LastNightText);
        Assert.Equal(PtBr.Mask, vm.Sleep.CardHeadline);
        Assert.Equal(PtBr.Mask, vm.Sleep.CardTrend);
        Assert.Empty(vm.Sleep.CardSpark);
        Assert.Equal(PtBr.Mask, vm.Metrics[0].TodayText);
    }

    [Fact]
    public async Task Health_draws_the_distance_in_km_until_another_metric_is_picked()
    {
        var h = new Harness();
        var vm = new HealthViewModel(new FakeQuery<HealthOverview>(Samples.Health()), h.Context);
        await vm.RefreshAsync();

        Assert.Equal(HealthMetric.Distance, vm.SelectedMetric?.Metric);
        Assert.Single(vm.Metrics, m => m.IsSelected);

        vm.SelectMetricCommand.Execute(vm.Metrics.Single(m => m.Metric == HealthMetric.Steps));

        Assert.Equal(HealthMetric.Steps, vm.SelectedMetric?.Metric);
    }

    [Fact]
    public async Task Health_asks_to_sign_in_again_but_keeps_showing_the_stored_data()
    {
        var h = new Harness();
        var vm = new HealthViewModel(new FakeQuery<HealthOverview>(Samples.Health()), h.Context);
        await vm.RefreshAsync();
        Assert.False(vm.NeedsSignIn);
        Assert.False(vm.ShowSignInNotice);

        h.Control.Raise(new SourceStatus(SourceIds.Health, SourceState.Error, h.Time.GetUtcNow().AddDays(-1), null, CollectorErrorKind.Unauthorized, "Entre de novo.", 1));

        Assert.True(vm.NeedsSignIn);
        Assert.True(vm.HasData);
        Assert.True(vm.ShowSignInNotice);
        Assert.Equal("Entre de novo.", vm.Status.Text);
        Assert.Equal("8.432", vm.CardHeadline); // the dashboard keeps working with what is stored
        Assert.Contains("Entre de novo", vm.EmptyText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_successful_run_of_its_source_reloads_the_area()
    {
        var h = new Harness();
        var query = new FakeQuery<AiOverview>(Samples.Ai());
        var vm = new AiViewModel(query, h.Context);
        await vm.RefreshAsync();
        int before = query.Calls;

        h.Control.Raise(new SourceStatus(SourceIds.Ai, SourceState.Running, null, null, null, null, 0));
        Assert.Equal(before, query.Calls);
        Assert.Equal("atualizando…", vm.Status.Text);

        h.Control.Raise(new SourceStatus(SourceIds.Ai, SourceState.Ok, h.Time.GetUtcNow(), null, null, null, 0));
        Assert.Equal(before + 1, query.Calls);
        Assert.Equal("atualizado agora", vm.Status.Text);

        h.Control.Raise(new SourceStatus(SourceIds.Finance, SourceState.Ok, h.Time.GetUtcNow(), null, null, null, 0));
        Assert.Equal(before + 1, query.Calls);
    }

    [Fact]
    public async Task The_status_text_ages_with_the_clock()
    {
        var h = new Harness();
        var vm = new AiViewModel(new FakeQuery<AiOverview>(Samples.Ai()), h.Context);
        h.Control.Raise(new SourceStatus(SourceIds.Ai, SourceState.Ok, h.Time.GetUtcNow(), null, null, null, 0));

        h.Time.Advance(TimeSpan.FromMinutes(5));
        await vm.RefreshAsync();

        Assert.Equal("atualizado há 5 min", vm.Status.Text);
    }

    [Fact]
    public async Task A_failing_query_shows_a_generic_message_and_reports_an_unreachable_database()
    {
        var h = new Harness();
        var query = new FakeQuery<AiOverview>(Samples.Ai()) { Failure = new TimeoutException("mongodb://" + "user:secret" + "@host") };
        var vm = new AiViewModel(query, h.Context);
        int unreachable = 0;
        vm.DatabaseUnreachable += (_, _) => unreachable++;

        await vm.RefreshAsync();

        Assert.Equal("Não foi possível consultar o banco.", vm.LoadError);
        Assert.DoesNotContain("secret", vm.LoadError);
        Assert.Equal(1, unreachable);
        Assert.True(vm.IsLoaded);

        query.Failure = new InvalidOperationException("detalhe com dado");
        await vm.RefreshAsync();
        Assert.Equal("Não foi possível ler os dados.", vm.LoadError);
        Assert.Equal(1, unreachable);
    }

    [Fact]
    public async Task Refresh_now_asks_the_scheduler_for_each_source_of_the_area()
    {
        var h = new Harness();
        var vm = new SitesViewModel(new FakeQuery<SitesOverview>(Samples.Sites()), h.Context);

        await vm.RefreshNowCommand.ExecuteAsync(null);

        Assert.Equal([SourceIds.SitesAnalytics, SourceIds.SitesUptime], h.Control.Refreshed);
    }
}
