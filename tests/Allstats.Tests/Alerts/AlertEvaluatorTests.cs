using Allstats.Core.Alerts;
using Allstats.Core.Collection;
using Allstats.Core.Config;
using Allstats.Core.Overview;
using Microsoft.Extensions.Time.Testing;

namespace Allstats.Tests.Alerts;

public class AlertEvaluatorTests
{
    private static readonly DateTimeOffset Noon = new(2026, 12, 2, 15, 0, 0, TimeSpan.Zero);

    private static FakeTimeProvider Clock(DateTimeOffset? now = null, TimeSpan? offset = null)
    {
        var time = new FakeTimeProvider(now ?? Noon);
        time.SetLocalTimeZone(offset is { } o ? TimeZoneInfo.CreateCustomTimeZone("test", o, "test", "test") : TimeZoneInfo.Utc);
        return time;
    }

    private static SourceStatus Status(string id, SourceState state = SourceState.Ok, DateTimeOffset? last = null, CollectorErrorKind? kind = null) =>
        new(id, state, last ?? Noon, null, kind, null, 0);

    private static Dictionary<string, SourceStatus> Active(params string[] ids) =>
        ids.ToDictionary(id => id, id => Status(id), StringComparer.Ordinal);

    private static AlertInput Input(
        FinanceOverview? finance = null,
        AiOverview? ai = null,
        SitesOverview? sites = null,
        IReadOnlyDictionary<string, SourceStatus>? statuses = null,
        IReadOnlyDictionary<string, TimeSpan>? intervals = null) =>
        new(finance, ai, sites, statuses ?? Active(SourceIds.All.ToArray()), intervals ?? new Dictionary<string, TimeSpan>());

    private static FinanceOverview FinanceWith(params string[] dueDates) => new(
        Noon, "2026-12-02", 1m, 1m, 1m, 1m, [], new SpendingComparison(0, 0), [],
        dueDates.Select((d, i) => new UpcomingBill($"b{i}", "Banco Exemplo", "Cartão Ana", d, null, 100m, null)).ToList(), []);

    private static AiOverview AiWith(double? fiveHour, double? weekly) => new(
        Noon, new AiTotalOverview(0, [], null, null),
        [new AiProviderOverview("claude", 0, [], fiveHour, null, weekly, null, null, null, null, null, null, null, null, null, null)]);

    private static SitesOverview SitesWith(bool? up = null, int? certificateDays = null) => new(
        Noon, Noon,
        [new SiteOverview("exemplo", "Exemplo", "https://exemplo.example.com",
            up is { } isUp ? new SiteCheckSummary(Noon, isUp, isUp ? 200 : null, null) : null,
            certificateDays, null, null, null, null, [])]);

    private static IReadOnlyList<AppAlert> Evaluate(AlertInput input, AllstatsSettings? settings = null, FakeTimeProvider? time = null) =>
        AlertEvaluator.Evaluate(input, settings ?? new AllstatsSettings(), time ?? Clock());

    // ---- bills ----

    [Theory]
    [InlineData("2026-12-02", true, "vence hoje")]
    [InlineData("2026-12-03", true, "vence amanhã")]
    [InlineData("2026-12-05", true, "vence em 3 dias")]
    [InlineData("2026-12-06", false, "")]
    public void A_bill_alerts_from_today_up_to_the_limit(string due, bool alerts, string text)
    {
        IReadOnlyList<AppAlert> result = Evaluate(Input(finance: FinanceWith(due)));

        if (alerts)
        {
            AppAlert alert = Assert.Single(result);
            Assert.Equal(AlertKind.BillDue, alert.Kind);
            Assert.Equal(AlertArea.Finance, alert.Area);
            Assert.Contains(text, alert.Detail);
        }
        else
        {
            Assert.Empty(result);
        }
    }

    [Fact]
    public void The_bill_window_is_a_setting()
    {
        var settings = new AllstatsSettings { Alerts = new AlertSettings { BillDueDays = 7 } };

        Assert.Single(Evaluate(Input(finance: FinanceWith("2026-12-09")), settings));
        Assert.Empty(Evaluate(Input(finance: FinanceWith("2026-12-10")), settings));
    }

    [Fact]
    public void A_bill_due_yesterday_is_no_longer_upcoming()
    {
        Assert.Empty(Evaluate(Input(finance: FinanceWith("2026-12-01"))));
    }

    [Fact]
    public void The_bill_follows_the_local_day_not_the_utc_day()
    {
        // 02:00 UTC on the 3rd is still 23:00 on the 2nd in UTC-3: a bill due on the 2nd is due today.
        FakeTimeProvider beforeMidnight = Clock(new DateTimeOffset(2026, 12, 3, 2, 0, 0, TimeSpan.Zero), TimeSpan.FromHours(-3));
        AppAlert today = Assert.Single(Evaluate(Input(finance: FinanceWith("2026-12-02")), time: beforeMidnight));
        Assert.Contains("vence hoje", today.Detail);

        // One hour later it is the 3rd locally: the same bill is overdue and not "upcoming" any more.
        beforeMidnight.Advance(TimeSpan.FromHours(1));
        Assert.Empty(Evaluate(Input(finance: FinanceWith("2026-12-02")), time: beforeMidnight));

        // And a bill due on the 3rd turns from "amanhã" into "hoje" at that moment.
        AppAlert tomorrow = Assert.Single(Evaluate(Input(finance: FinanceWith("2026-12-03")), time: Clock(new DateTimeOffset(2026, 12, 3, 2, 0, 0, TimeSpan.Zero), TimeSpan.FromHours(-3))));
        Assert.Contains("vence amanhã", tomorrow.Detail);
        AppAlert now = Assert.Single(Evaluate(Input(finance: FinanceWith("2026-12-03")), time: beforeMidnight));
        Assert.Contains("vence hoje", now.Detail);
    }

    [Fact]
    public void A_bill_alert_never_carries_an_amount()
    {
        AppAlert alert = Assert.Single(Evaluate(Input(finance: FinanceWith("2026-12-02"))));

        Assert.DoesNotContain("100", alert.Title + alert.Detail + alert.NotificationText);
        Assert.DoesNotContain("R$", alert.Title + alert.Detail + alert.NotificationText);
        Assert.DoesNotContain("Banco Exemplo", alert.NotificationText);
    }

    // ---- AI limit ----

    [Theory]
    [InlineData(89.9, false)]
    [InlineData(90.0, false)]
    [InlineData(90.1, true)]
    [InlineData(100.0, true)]
    public void An_ai_limit_alerts_above_the_threshold(double percent, bool alerts)
    {
        Assert.Equal(alerts, Evaluate(Input(ai: AiWith(percent, null))).Count == 1);
        Assert.Equal(alerts, Evaluate(Input(ai: AiWith(null, percent))).Count == 1);
    }

    [Fact]
    public void An_ai_provider_without_limits_raises_nothing()
    {
        Assert.Empty(Evaluate(Input(ai: AiWith(null, null))));
    }

    [Fact]
    public void Each_exhausted_window_is_its_own_alert()
    {
        IReadOnlyList<AppAlert> result = Evaluate(Input(ai: AiWith(95, 99)));

        Assert.Equal(2, result.Count);
        Assert.Equal(2, result.Select(a => a.Key).Distinct().Count());
    }

    // ---- sites ----

    [Fact]
    public void A_site_that_failed_its_last_check_alerts()
    {
        AppAlert alert = Assert.Single(Evaluate(Input(sites: SitesWith(up: false))));

        Assert.Equal(AlertKind.SiteDown, alert.Kind);
        Assert.Equal(AlertSeverity.Critical, alert.Severity);
        Assert.DoesNotContain("Exemplo", alert.NotificationText);
    }

    [Fact]
    public void A_site_that_is_up_or_never_checked_raises_nothing()
    {
        Assert.Empty(Evaluate(Input(sites: SitesWith(up: true))));
        Assert.Empty(Evaluate(Input(sites: SitesWith(up: null))));
    }

    [Theory]
    [InlineData(14, false)]
    [InlineData(13, true)]
    [InlineData(1, true)]
    [InlineData(0, true)]
    [InlineData(-2, true)]
    public void A_certificate_alerts_below_fourteen_days(int days, bool alerts)
    {
        IReadOnlyList<AppAlert> result = Evaluate(Input(sites: SitesWith(up: true, certificateDays: days)));

        Assert.Equal(alerts, result.Count == 1);
        if (alerts)
        {
            Assert.Equal(AlertKind.CertificateExpiring, result[0].Kind);
        }
    }

    [Fact]
    public void An_unknown_certificate_raises_nothing()
    {
        Assert.Empty(Evaluate(Input(sites: SitesWith(up: true, certificateDays: null))));
    }

    [Fact]
    public void The_certificate_limit_is_a_setting()
    {
        var settings = new AllstatsSettings { Alerts = new AlertSettings { CertificateDays = 30 } };

        Assert.Single(Evaluate(Input(sites: SitesWith(true, 29)), settings));
        Assert.Empty(Evaluate(Input(sites: SitesWith(true, 30)), settings));
    }

    // ---- Google sign-in ----

    [Fact]
    public void A_google_login_that_expired_alerts()
    {
        var statuses = new Dictionary<string, SourceStatus>
        {
            [SourceIds.Health] = Status(SourceIds.Health, SourceState.Error, kind: CollectorErrorKind.Unauthorized),
        };

        AppAlert alert = Assert.Single(Evaluate(Input(statuses: statuses)));

        Assert.Equal(AlertKind.GoogleSignIn, alert.Kind);
        Assert.Equal(AlertArea.Health, alert.Area);
    }

    [Theory]
    [InlineData(SourceState.Error, CollectorErrorKind.Network)]
    [InlineData(SourceState.Ok, null)]
    public void Other_health_problems_are_not_a_sign_in_alert(SourceState state, CollectorErrorKind? kind)
    {
        var statuses = new Dictionary<string, SourceStatus> { [SourceIds.Health] = Status(SourceIds.Health, state, kind: kind) };

        Assert.Empty(Evaluate(Input(statuses: statuses)));
    }

    [Fact]
    public void A_sign_in_problem_is_not_also_reported_as_stale()
    {
        var statuses = new Dictionary<string, SourceStatus>
        {
            [SourceIds.Health] = Status(SourceIds.Health, SourceState.Error, Noon.AddDays(-30), CollectorErrorKind.Unauthorized),
        };
        var intervals = new Dictionary<string, TimeSpan> { [SourceIds.Health] = TimeSpan.FromHours(2) };

        AppAlert alert = Assert.Single(Evaluate(Input(statuses: statuses, intervals: intervals)));
        Assert.Equal(AlertKind.GoogleSignIn, alert.Kind);
    }

    // ---- Strava sign-in ----

    [Fact]
    public void A_strava_login_that_expired_alerts_on_health_without_naming_a_value()
    {
        var statuses = new Dictionary<string, SourceStatus>
        {
            [SourceIds.Strava] = Status(SourceIds.Strava, SourceState.Error, Noon.AddDays(-30), CollectorErrorKind.Unauthorized),
        };
        var intervals = new Dictionary<string, TimeSpan> { [SourceIds.Strava] = TimeSpan.FromHours(1) };

        AppAlert alert = Assert.Single(Evaluate(Input(statuses: statuses, intervals: intervals)));

        Assert.Equal(AlertKind.StravaSignIn, alert.Kind);
        Assert.Equal(AlertArea.Health, alert.Area);
        Assert.Equal("strava-signin", alert.Key);
        Assert.StartsWith("Por que o aviso:", alert.Explanation, StringComparison.Ordinal);
        Assert.Equal("É preciso entrar de novo no Strava.", alert.NotificationText);
    }

    [Fact]
    public void A_strava_login_problem_says_nothing_when_strava_is_off()
    {
        var statuses = new Dictionary<string, SourceStatus>
        {
            [SourceIds.Strava] = Status(SourceIds.Strava, SourceState.Error, kind: CollectorErrorKind.Unauthorized),
        };
        var settings = new AllstatsSettings().WithSource(SourceIds.Strava, new SourceSettings { Enabled = false });

        Assert.Empty(Evaluate(Input(statuses: statuses), settings));
    }

    // ---- stale collection ----

    [Theory]
    [InlineData(5, false)]
    [InlineData(6, false)]
    [InlineData(7, true)]
    public void A_source_is_stale_after_three_intervals_without_success(int hoursSilent, bool alerts)
    {
        var statuses = new Dictionary<string, SourceStatus>
        {
            [SourceIds.Ai] = Status(SourceIds.Ai, last: Noon.AddHours(-hoursSilent)),
        };
        var intervals = new Dictionary<string, TimeSpan> { [SourceIds.Ai] = TimeSpan.FromHours(2) };

        IReadOnlyList<AppAlert> result = Evaluate(Input(statuses: statuses, intervals: intervals));

        Assert.Equal(alerts, result.Count == 1);
        if (alerts)
        {
            Assert.Equal(AlertKind.StaleCollection, result[0].Kind);
            Assert.Equal("stale:ai", result[0].Key);
        }
    }

    [Fact]
    public void A_source_that_never_succeeded_is_not_called_stale()
    {
        var statuses = new Dictionary<string, SourceStatus>
        {
            [SourceIds.Ai] = new(SourceIds.Ai, SourceState.Idle, null, null, null, null, 0),
        };
        var intervals = new Dictionary<string, TimeSpan> { [SourceIds.Ai] = TimeSpan.FromHours(2) };

        Assert.Empty(Evaluate(Input(statuses: statuses, intervals: intervals)));
    }

    [Fact]
    public void The_stale_multiplier_is_a_setting()
    {
        var statuses = new Dictionary<string, SourceStatus> { [SourceIds.Ai] = Status(SourceIds.Ai, last: Noon.AddHours(-5)) };
        var intervals = new Dictionary<string, TimeSpan> { [SourceIds.Ai] = TimeSpan.FromHours(2) };
        var settings = new AllstatsSettings { Alerts = new AlertSettings { StaleIntervalMultiplier = 2 } };

        Assert.Single(Evaluate(Input(statuses: statuses, intervals: intervals), settings));
    }

    [Fact]
    public void A_stale_alert_names_the_silence_in_whole_units()
    {
        var statuses = new Dictionary<string, SourceStatus> { [SourceIds.Finance] = Status(SourceIds.Finance, last: Noon.AddDays(-2)) };
        var intervals = new Dictionary<string, TimeSpan> { [SourceIds.Finance] = TimeSpan.FromHours(4) };

        AppAlert alert = Assert.Single(Evaluate(Input(statuses: statuses, intervals: intervals)));

        Assert.Contains("há 2 dias", alert.Detail);
        Assert.Equal(AlertArea.Finance, alert.Area);
    }

    // ---- disabled and not configured sources ----

    [Fact]
    public void A_source_that_is_switched_off_raises_nothing()
    {
        // Everything would alert: a bill today, an exhausted limit, a site down, an old certificate and a stale source.
        var statuses = Active(SourceIds.All.ToArray());
        var intervals = SourceIds.All.ToDictionary(id => id, _ => TimeSpan.FromHours(1), StringComparer.Ordinal);
        statuses[SourceIds.Ai] = Status(SourceIds.Ai, last: Noon.AddDays(-5));
        AlertInput input = Input(FinanceWith("2026-12-02"), AiWith(99, 99), SitesWith(false, 3), statuses, intervals);
        Assert.NotEmpty(Evaluate(input));

        var off = new AllstatsSettings()
            .WithSource(SourceIds.Finance, new SourceSettings { Enabled = false })
            .WithSource(SourceIds.Ai, new SourceSettings { Enabled = false })
            .WithSource(SourceIds.SitesUptime, new SourceSettings { Enabled = false })
            .WithSource(SourceIds.SitesAnalytics, new SourceSettings { Enabled = false })
            .WithSource(SourceIds.Health, new SourceSettings { Enabled = false });

        Assert.Empty(Evaluate(input, off));
    }

    [Theory]
    [InlineData(SourceState.Disabled)]
    [InlineData(SourceState.NotConfigured)]
    public void A_source_that_is_disabled_or_not_configured_in_the_scheduler_raises_nothing(SourceState state)
    {
        var statuses = SourceIds.All.ToDictionary(id => id, id => Status(id, state, Noon.AddDays(-9)), StringComparer.Ordinal);
        var intervals = SourceIds.All.ToDictionary(id => id, _ => TimeSpan.FromHours(1), StringComparer.Ordinal);

        Assert.Empty(Evaluate(Input(FinanceWith("2026-12-02"), AiWith(99, 99), SitesWith(false, 3), statuses, intervals)));
    }

    [Fact]
    public void A_source_that_never_reported_raises_nothing()
    {
        Assert.Empty(Evaluate(Input(FinanceWith("2026-12-02"), AiWith(99, 99), SitesWith(false, 3), new Dictionary<string, SourceStatus>())));
    }

    [Fact]
    public void Demonstration_mode_alerts_on_the_synthetic_data_but_not_on_collectors()
    {
        var statuses = SourceIds.All.ToDictionary(id => id, id => Status(id, SourceState.Disabled, Noon.AddDays(-9)), StringComparer.Ordinal);
        statuses[SourceIds.Health] = Status(SourceIds.Health, SourceState.Error, kind: CollectorErrorKind.Unauthorized);
        var intervals = SourceIds.All.ToDictionary(id => id, _ => TimeSpan.FromHours(1), StringComparer.Ordinal);

        IReadOnlyList<AppAlert> result = Evaluate(
            Input(FinanceWith("2026-12-02"), AiWith(99, null), SitesWith(false, 3), statuses, intervals),
            new AllstatsSettings { DemoMode = true });

        Assert.Equal(
            [AlertKind.BillDue, AlertKind.AiLimit, AlertKind.SiteDown, AlertKind.CertificateExpiring],
            result.Select(a => a.Kind).Order());
        Assert.DoesNotContain(result, a => a.Kind is AlertKind.GoogleSignIn or AlertKind.StaleCollection);
    }

    // ---- order and notification text ----

    [Fact]
    public void Critical_alerts_come_first()
    {
        IReadOnlyList<AppAlert> result = Evaluate(Input(finance: FinanceWith("2026-12-05"), sites: SitesWith(up: false)));

        Assert.Equal([AlertKind.SiteDown, AlertKind.BillDue], result.Select(a => a.Kind));
    }

    [Fact]
    public void No_notification_text_names_anything()
    {
        var statuses = SourceIds.All.ToDictionary(id => id, id => Status(id, last: Noon.AddDays(-3)), StringComparer.Ordinal);
        statuses[SourceIds.Health] = Status(SourceIds.Health, SourceState.Error, kind: CollectorErrorKind.Unauthorized);
        var intervals = SourceIds.All.ToDictionary(id => id, _ => TimeSpan.FromHours(1), StringComparer.Ordinal);

        IReadOnlyList<AppAlert> result = Evaluate(Input(FinanceWith("2026-12-02"), AiWith(99, 99), SitesWith(false, 3), statuses, intervals));

        Assert.Equal(6, result.Select(a => a.Kind).Distinct().Count());
        foreach (AppAlert alert in result)
        {
            Assert.DoesNotMatch(@"\d", alert.NotificationText);
            Assert.DoesNotContain("Exemplo", alert.NotificationText);
            Assert.DoesNotContain("Banco", alert.NotificationText);
            Assert.DoesNotContain("claude", alert.NotificationText);
        }
    }

    [Fact]
    public void An_alert_has_the_same_key_on_every_evaluation()
    {
        AlertInput input = Input(FinanceWith("2026-12-02"), AiWith(99, 99), SitesWith(false, 3));

        Assert.Equal(Evaluate(input).Select(a => a.Key), Evaluate(input).Select(a => a.Key));
    }

    // ---- tracker ----

    [Fact]
    public void The_tracker_reports_an_alert_once()
    {
        AlertInput input = Input(sites: SitesWith(up: false));
        var tracker = new AlertTracker();

        Assert.Single(tracker.Update(Evaluate(input)));
        Assert.Empty(tracker.Update(Evaluate(input)));
        Assert.Empty(tracker.Update(Evaluate(input)));
    }

    [Fact]
    public void The_tracker_reports_a_new_alert_next_to_an_old_one()
    {
        var tracker = new AlertTracker();
        tracker.Update(Evaluate(Input(sites: SitesWith(up: false))));

        IReadOnlyList<AppAlert> added = tracker.Update(Evaluate(Input(sites: SitesWith(up: false), ai: AiWith(95, null))));

        Assert.Equal(AlertKind.AiLimit, Assert.Single(added).Kind);
    }

    [Fact]
    public void The_tracker_reports_again_after_the_condition_cleared()
    {
        var tracker = new AlertTracker();

        Assert.Single(tracker.Update(Evaluate(Input(sites: SitesWith(up: false)))));
        Assert.Empty(tracker.Update(Evaluate(Input(sites: SitesWith(up: true)))));
        Assert.Single(tracker.Update(Evaluate(Input(sites: SitesWith(up: false)))));
    }

    [Fact]
    public void The_tracker_reports_everything_again_after_a_reset()
    {
        var tracker = new AlertTracker();
        IReadOnlyList<AppAlert> alerts = Evaluate(Input(sites: SitesWith(up: false)));
        tracker.Update(alerts);

        tracker.Reset();

        Assert.Single(tracker.Update(alerts));
    }

    // ---- settings ----

    [Fact]
    public void The_defaults_are_the_documented_ones()
    {
        AlertSettings defaults = new AllstatsSettings().Alerts;

        Assert.Equal(3, defaults.BillDueDays);
        Assert.Equal(90, defaults.AiLimitPercent);
        Assert.Equal(14, defaults.CertificateDays);
        Assert.Equal(3, defaults.StaleIntervalMultiplier);
        Assert.True(defaults.NotificationsEnabled);
    }

    [Fact]
    public void The_effective_interval_is_the_configured_one_or_the_default()
    {
        var settings = new AllstatsSettings().WithSource(SourceIds.Ai, new SourceSettings { Interval = TimeSpan.FromMinutes(10) });

        Assert.Equal(TimeSpan.FromMinutes(10), settings.EffectiveInterval(SourceIds.Ai, TimeSpan.FromHours(1)));
        Assert.Equal(TimeSpan.FromHours(1), settings.EffectiveInterval(SourceIds.Finance, TimeSpan.FromHours(1)));
    }

    // ---- explanations ----

    [Fact]
    public void Every_alert_explains_why_it_is_on_and_what_to_do_without_an_amount()
    {
        Dictionary<string, SourceStatus> statuses = Active(SourceIds.Finance, SourceIds.SitesUptime, SourceIds.SitesAnalytics);
        statuses[SourceIds.Health] = Status(SourceIds.Health, SourceState.Error, kind: CollectorErrorKind.Unauthorized);
        statuses[SourceIds.Ai] = Status(SourceIds.Ai, last: Noon.AddHours(-7));
        var intervals = new Dictionary<string, TimeSpan> { [SourceIds.Ai] = TimeSpan.FromHours(2) };

        IReadOnlyList<AppAlert> result = Evaluate(Input(
            finance: FinanceWith("2026-12-03"),
            ai: AiWith(95, null),
            sites: new SitesOverview(Noon, Noon,
            [
                new SiteOverview("fora", "Fora", "https://fora.example.com", new SiteCheckSummary(Noon, false, null, null), null, null, null, null, null, []),
                new SiteOverview("cert", "Cert", "https://cert.example.com", new SiteCheckSummary(Noon, true, 200, null), 5, null, null, null, null, []),
            ]),
            statuses: statuses,
            intervals: intervals));

        Assert.Equal(
            [AlertKind.BillDue, AlertKind.AiLimit, AlertKind.SiteDown, AlertKind.CertificateExpiring, AlertKind.GoogleSignIn, AlertKind.StaleCollection],
            result.Select(a => a.Kind).Distinct().Order().ToArray());
        foreach (AppAlert alert in result)
        {
            Assert.StartsWith("Por que o aviso:", alert.Explanation, StringComparison.Ordinal);
            Assert.Contains("O que fazer:", alert.Explanation, StringComparison.Ordinal);
            Assert.DoesNotContain("R$", alert.Explanation, StringComparison.Ordinal);
        }

        AppAlert bill = result.Single(a => a.Kind == AlertKind.BillDue);
        Assert.Contains("03/12", bill.Explanation, StringComparison.Ordinal);
        Assert.Contains("3 dias", bill.Explanation, StringComparison.Ordinal);
        Assert.DoesNotContain("100", bill.Explanation, StringComparison.Ordinal);
        Assert.Contains("2 horas", result.Single(a => a.Kind == AlertKind.StaleCollection).Explanation, StringComparison.Ordinal);
    }
}
