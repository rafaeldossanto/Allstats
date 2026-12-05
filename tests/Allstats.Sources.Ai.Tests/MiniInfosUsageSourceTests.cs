using Allstats.Sources.Ai.Tests.Support;
using Microsoft.Extensions.Time.Testing;
using MiniInfos.Providers;
using MiniInfos.Subscriptions;

namespace Allstats.Sources.Ai.Tests;

/// <summary>The adapter over MiniInfos, tested with fake providers (never the real ones).</summary>
public sealed class MiniInfosUsageSourceTests : IDisposable
{
    // 2026-03-15 12:00 UTC is 09:00 on 2026-03-15 at UTC-3.
    private static readonly DateTimeOffset Now = new(2026, 3, 15, 12, 0, 0, TimeSpan.Zero);

    private readonly TempFolders _folders = new();
    private readonly FakeTimeProvider _time;

    public MiniInfosUsageSourceTests()
    {
        _time = new FakeTimeProvider(Now);
        _time.SetLocalTimeZone(TimeZoneInfo.CreateCustomTimeZone("Test-3", TimeSpan.FromHours(-3), "Test", "Test"));
    }

    public void Dispose() => _folders.Dispose();

    private MiniInfosUsageSource Source(params FakeProvider[] providers) => new(_folders.Paths, () => providers);

    private AiUsageRequest Request(int historyDays = 2) => new(_time, historyDays);

    private static RateLimit Limit(double percent, DateTimeOffset resetsAt) =>
        new("kind", percent, resetsAt.UtcDateTime.ToString("O"));

    private void Declare(Subscription subscription) =>
        new SubscriptionStore(Path.Combine(_folders.Paths.AiDataDir, AiDataImporter.SubscriptionsFileName)).Save(subscription);

    [Fact]
    public async Task It_reads_each_installed_provider_with_the_account_limits_and_flushes_its_ledger()
    {
        var claude = new FakeProvider("claude");

        AiUsageSnapshot snapshot = await Source(claude).ReadAsync(Request(), TestContext.Current.CancellationToken);

        Assert.Equal("claude", Assert.Single(snapshot.Providers).ProviderId);
        Assert.Empty(snapshot.FailedProviders);
        Assert.True(claude.LastIsShown);
        Assert.Equal(1, claude.Flushes);
    }

    [Fact]
    public async Task No_installed_provider_is_an_empty_snapshot_not_an_error()
    {
        AiUsageSnapshot none = await Source(new FakeProvider("claude") { Installed = false }).ReadAsync(Request(), TestContext.Current.CancellationToken);
        AiUsageSnapshot noProviders = await Source().ReadAsync(Request(), TestContext.Current.CancellationToken);

        Assert.Empty(none.Providers);
        Assert.Empty(none.FailedProviders);
        Assert.Empty(noProviders.Providers);
    }

    [Fact]
    public async Task A_provider_that_is_not_installed_is_not_read()
    {
        var absent = new FakeProvider("codex") { Installed = false };
        var present = new FakeProvider("claude");

        AiUsageSnapshot snapshot = await Source(absent, present).ReadAsync(Request(), TestContext.Current.CancellationToken);

        Assert.Equal(["claude"], snapshot.Providers.Select(p => p.ProviderId));
        Assert.Null(absent.LastIsShown);
    }

    [Fact]
    public async Task A_failing_provider_is_reported_by_id_and_the_others_still_come()
    {
        var broken = new FakeProvider("codex") { Failure = new IOException(@"C:\Users\ana\.codex\sessions\segredo.jsonl") };
        var fine = new FakeProvider("claude");

        AiUsageSnapshot snapshot = await Source(broken, fine).ReadAsync(Request(), TestContext.Current.CancellationToken);

        Assert.Equal(["claude"], snapshot.Providers.Select(p => p.ProviderId));
        Assert.Equal(["codex"], snapshot.FailedProviders);
    }

    [Fact]
    public async Task Every_provider_failing_is_a_snapshot_with_only_failures()
    {
        var broken = new FakeProvider("codex") { Failure = new InvalidOperationException("x") };

        AiUsageSnapshot snapshot = await Source(broken).ReadAsync(Request(), TestContext.Current.CancellationToken);

        Assert.Empty(snapshot.Providers);
        Assert.Equal(["codex"], snapshot.FailedProviders);
    }

    [Fact]
    public async Task It_maps_the_windows_their_limits_and_their_tokens_and_drops_a_limit_that_already_reset()
    {
        var claude = new FakeProvider("claude")
        {
            ShortWindow = new PlanWindow(TimeSpan.FromHours(5), Limit(40, Now.AddHours(3))),
            LongWindow = new PlanWindow(TimeSpan.FromDays(7), Limit(90, Now.AddHours(-1))), // reset one hour ago: stale
            ShortTokens = new TokenCount(1, 2, 3, 4),
            LongTokens = new TokenCount(10, 20, 30, 40),
        };

        AiProviderUsage usage = Assert.Single((await Source(claude).ReadAsync(Request(), TestContext.Current.CancellationToken)).Providers);

        Assert.Equal(40, usage.FiveHour!.PercentUsed);
        Assert.Equal(Now.AddHours(3), usage.FiveHour.ResetsAt);
        Assert.Null(usage.Weekly);
        Assert.Equal(10, usage.FiveHourTokens);
        Assert.Equal(100, usage.WeekTokens);
    }

    [Fact]
    public async Task A_provider_that_only_counts_tokens_has_no_percent()
    {
        AiProviderUsage usage = Assert.Single(
            (await Source(new FakeProvider("gemini")).ReadAsync(Request(), TestContext.Current.CancellationToken)).Providers);

        Assert.Null(usage.FiveHour);
        Assert.Null(usage.Weekly);
    }

    [Fact]
    public async Task Days_are_split_at_the_local_midnight_newest_first_with_every_counter()
    {
        var claude = new FakeProvider("claude");
        claude.Add(Now.AddHours(-1), input: 100, cacheRead: 5);       // 08:00 local, 15th
        claude.Add(new DateTimeOffset(2026, 3, 15, 2, 0, 0, TimeSpan.Zero), output: 50); // 23:00 local on the 14th (still the 15th in UTC)
        claude.Add(new DateTimeOffset(2026, 3, 13, 20, 0, 0, TimeSpan.Zero), cacheWrite: 7); // 17:00 local, 13th
        claude.Add(new DateTimeOffset(2026, 3, 1, 12, 0, 0, TimeSpan.Zero), input: 999);      // older than the history

        AiProviderUsage usage = Assert.Single((await Source(claude).ReadAsync(Request(historyDays: 2), TestContext.Current.CancellationToken)).Providers);

        Assert.Equal(["2026-03-15", "2026-03-14", "2026-03-13"], usage.Days.Select(d => d.Day));
        Assert.Equal(new AiTokens(100, 0, 5, 0), usage.Days[0].Tokens);
        Assert.Equal(new AiTokens(0, 50, 0, 0), usage.Days[1].Tokens);
        Assert.Equal(new AiTokens(0, 0, 0, 7), usage.Days[2].Tokens);
    }

    [Fact]
    public async Task With_no_history_it_returns_only_today()
    {
        var claude = new FakeProvider("claude");
        claude.Add(Now.AddHours(-1), input: 10);

        AiProviderUsage usage = Assert.Single((await Source(claude).ReadAsync(Request(historyDays: 0), TestContext.Current.CancellationToken)).Providers);

        AiDayUsage today = Assert.Single(usage.Days);
        Assert.Equal("2026-03-15", today.Day);
        Assert.Equal(10, today.Tokens.Total);
    }

    [Fact]
    public async Task Thirty_days_of_history_give_thirty_one_days_with_zeros_where_nothing_was_used()
    {
        AiProviderUsage usage = Assert.Single(
            (await Source(new FakeProvider("claude")).ReadAsync(Request(historyDays: 30), TestContext.Current.CancellationToken)).Providers);

        Assert.Equal(31, usage.Days.Count);
        Assert.Equal("2026-02-13", usage.Days[^1].Day);
        Assert.All(usage.Days, d => Assert.Equal(0, d.Tokens.Total));
    }

    [Fact]
    public async Task The_subscription_comes_with_its_cycle_the_providers_tokens_in_it_and_the_cost()
    {
        var claude = new FakeProvider("claude");
        claude.Add(Now.AddHours(-1), input: 100);
        claude.Add(new DateTimeOffset(2026, 3, 13, 20, 0, 0, TimeSpan.Zero), output: 57);
        claude.Add(new DateTimeOffset(2026, 3, 1, 12, 0, 0, TimeSpan.Zero), input: 999); // before the cycle
        var codex = new FakeProvider("codex");
        codex.Add(Now.AddHours(-1), input: 5);
        Declare(Subscription.New("Plano Exemplo", ["claude"], 100m, "usd", BillingPeriod.Monthly, new DateOnly(2026, 3, 10)));

        AiUsageSnapshot snapshot = await Source(claude, codex).ReadAsync(Request(), TestContext.Current.CancellationToken);

        AiSubscriptionReading subscription = snapshot.Providers.Single(p => p.ProviderId == "claude").Subscription!;
        Assert.Equal("Plano Exemplo", subscription.Plan);
        Assert.Equal(100m, subscription.Price);
        Assert.Equal("USD", subscription.Currency);
        Assert.Equal(new DateTimeOffset(2026, 3, 10, 3, 0, 0, TimeSpan.Zero), subscription.CycleStart); // local midnight at UTC-3
        Assert.Equal(new DateTimeOffset(2026, 4, 10, 3, 0, 0, TimeSpan.Zero), subscription.CycleEnd);
        Assert.Equal(157, subscription.CycleTokens);
        Assert.True(subscription.CostPerMillionTokens > 0);
        Assert.Null(snapshot.Providers.Single(p => p.ProviderId == "codex").Subscription);
    }

    [Fact]
    public async Task A_subscription_without_tokens_in_its_cycle_has_no_cost_per_million()
    {
        Declare(Subscription.New("Plano Exemplo", ["claude"], 100m, "BRL", BillingPeriod.Yearly, new DateOnly(2026, 1, 1)));

        AiProviderUsage usage = Assert.Single((await Source(new FakeProvider("claude")).ReadAsync(Request(), TestContext.Current.CancellationToken)).Providers);

        Assert.Equal(0, usage.Subscription!.CycleTokens);
        Assert.Null(usage.Subscription.CostPerMillionTokens);
        Assert.Equal("BRL", usage.Subscription.Currency);
    }

    [Fact]
    public async Task With_two_subscriptions_for_a_provider_the_dearest_per_month_wins()
    {
        Declare(Subscription.New("Barato", ["claude"], 20m, "USD", BillingPeriod.Monthly, new DateOnly(2026, 3, 1)));
        Declare(Subscription.New("Caro", ["claude"], 200m, "USD", BillingPeriod.Monthly, new DateOnly(2026, 3, 1)));

        AiProviderUsage usage = Assert.Single((await Source(new FakeProvider("claude")).ReadAsync(Request(), TestContext.Current.CancellationToken)).Providers);

        Assert.Equal("Caro", usage.Subscription!.Plan);
    }

    [Fact]
    public async Task One_plan_covering_two_providers_shows_on_both()
    {
        Declare(Subscription.New("Google", ["gemini", "antigravity"], 20m, "USD", BillingPeriod.Monthly, new DateOnly(2026, 3, 1)));

        AiUsageSnapshot snapshot = await Source(new FakeProvider("gemini"), new FakeProvider("antigravity"), new FakeProvider("kimi"))
            .ReadAsync(Request(), TestContext.Current.CancellationToken);

        Assert.Equal("Google", snapshot.Providers.Single(p => p.ProviderId == "gemini").Subscription!.Plan);
        Assert.Equal("Google", snapshot.Providers.Single(p => p.ProviderId == "antigravity").Subscription!.Plan);
        Assert.Null(snapshot.Providers.Single(p => p.ProviderId == "kimi").Subscription);
    }

    [Fact]
    public async Task Cancellation_stops_the_read()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Source(new FakeProvider("claude")).ReadAsync(Request(), cancellation.Token));
    }
}
