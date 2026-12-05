using Allstats.Core.Collection;
using Allstats.Core.Config;
using Allstats.Data.Documents;
using Allstats.Sources.Ai.Tests.Support;
using Microsoft.Extensions.Time.Testing;

namespace Allstats.Sources.Ai.Tests;

public sealed class AiCollectorTests : IDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 3, 15, 12, 0, 0, TimeSpan.Zero);

    private readonly TempFolders _folders = new();
    private readonly FakeTimeProvider _time = new(Start);
    private readonly FakeAiUsageSource _source = new();
    private readonly FakeAiDailyRepository _daily = new();
    private readonly FakeAiStatusRepository _status = new();

    public void Dispose() => _folders.Dispose();

    private AiCollector Collector() => new(_source, new AiDataImporter(_folders.Paths, 2, TimeSpan.Zero), _daily, _status);

    private CollectionContext Context() =>
        new(new AllstatsSettings(), _time, _time.GetUtcNow(), CollectionTrigger.Scheduled);

    private static AiProviderUsage Claude(IReadOnlyList<AiDayUsage>? days = null) => new(
        "claude",
        new AiLimitReading(42.5, new DateTimeOffset(2026, 3, 15, 15, 0, 0, TimeSpan.Zero)),
        new AiLimitReading(10, new DateTimeOffset(2026, 3, 20, 0, 0, 0, TimeSpan.Zero)),
        1_000,
        7_000,
        days ?? [new AiDayUsage("2026-03-15", new AiTokens(10, 20, 30, 40))],
        new AiSubscriptionReading(
            "Plano Exemplo",
            100m,
            "USD",
            new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 4, 1, 0, 0, 0, TimeSpan.Zero),
            50_000,
            2.5m));

    [Fact]
    public void It_is_the_ai_source_and_runs_every_minute()
    {
        AiCollector collector = Collector();

        Assert.Equal(SourceIds.Ai, collector.SourceId);
        Assert.Equal("ai", collector.SourceId);
        Assert.Equal(TimeSpan.FromMinutes(1), collector.DefaultInterval);
    }

    [Fact]
    public async Task It_maps_a_provider_to_ai_status()
    {
        _source.Answer = _ => new AiUsageSnapshot([Claude()], []);

        await Collector().CollectAsync(Context(), TestContext.Current.CancellationToken);

        AiStatusDocument status = Assert.Single(_status.Written);
        Assert.Equal("claude", status.Provider);
        Assert.Equal(42.5, status.FiveHourPercent);
        Assert.Equal(new DateTimeOffset(2026, 3, 15, 15, 0, 0, TimeSpan.Zero), status.FiveHourResetsAt);
        Assert.Equal(10, status.WeeklyPercent);
        Assert.Equal(new DateTimeOffset(2026, 3, 20, 0, 0, 0, TimeSpan.Zero), status.WeeklyResetsAt);
        Assert.Equal(1_000, status.FiveHourTokens);
        Assert.Equal(7_000, status.WeekTokens);
        Assert.Equal(50_000, status.CycleTokens);
        Assert.Equal("Plano Exemplo", status.SubscriptionName);
        Assert.Equal(100m, status.SubscriptionPrice);
        Assert.Equal("USD", status.Currency);
        Assert.Equal(new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.Zero), status.CycleStart);
        Assert.Equal(new DateTimeOffset(2026, 4, 1, 0, 0, 0, TimeSpan.Zero), status.CycleEnd);
        Assert.Equal(2.5m, status.CostPerMillionTokens);
        Assert.Equal(Start, status.UpdatedAt);
    }

    [Fact]
    public async Task A_provider_without_limits_or_subscription_leaves_those_fields_empty()
    {
        _source.Answer = _ => new AiUsageSnapshot([new AiProviderUsage("gemini", null, null, 5, 6, [], null)], []);

        await Collector().CollectAsync(Context(), TestContext.Current.CancellationToken);

        AiStatusDocument status = Assert.Single(_status.Written);
        Assert.Null(status.FiveHourPercent);
        Assert.Null(status.WeeklyPercent);
        Assert.Null(status.CycleTokens);
        Assert.Null(status.SubscriptionName);
        Assert.Null(status.CostPerMillionTokens);
        Assert.Equal(5, status.FiveHourTokens);
        Assert.Equal(6, status.WeekTokens);
    }

    [Fact]
    public async Task It_maps_days_to_ai_daily_with_the_total_as_the_sum()
    {
        _source.Answer = _ => new AiUsageSnapshot(
            [Claude([new AiDayUsage("2026-03-15", new AiTokens(10, 20, 30, 40)), new AiDayUsage("2026-03-14", new AiTokens(1, 2, 3, 4))])],
            []);

        int written = await Collector().CollectAsync(Context(), TestContext.Current.CancellationToken);

        Assert.Equal(3, written); // one status and two days
        Assert.Equal(2, _daily.Written.Count);
        AiDailyDocument today = _daily.Written.Single(d => d.Day == "2026-03-15");
        Assert.Equal("claude", today.Provider);
        Assert.Equal(10, today.InputTokens);
        Assert.Equal(20, today.OutputTokens);
        Assert.Equal(30, today.CacheReadTokens);
        Assert.Equal(40, today.CacheWriteTokens);
        Assert.Equal(100, today.TotalTokens);
        Assert.Equal(10, _daily.Written.Single(d => d.Day == "2026-03-14").TotalTokens);
    }

    [Fact]
    public async Task The_first_run_asks_for_thirty_days_of_history_and_later_runs_for_yesterday_and_today()
    {
        _source.Answer = _ => new AiUsageSnapshot([Claude()], []);
        AiCollector collector = Collector();

        await collector.CollectAsync(Context(), TestContext.Current.CancellationToken);
        await collector.CollectAsync(Context(), TestContext.Current.CancellationToken);

        Assert.Equal(2, _source.Requests.Count);
        Assert.Equal(30, _source.Requests[0].HistoryDays);
        Assert.Equal(1, _source.Requests[1].HistoryDays);
        Assert.Same(_time, _source.Requests[0].Time);
    }

    [Fact]
    public async Task A_new_collector_backfills_again_because_the_upserts_are_idempotent()
    {
        _source.Answer = _ => new AiUsageSnapshot([Claude()], []);

        await Collector().CollectAsync(Context(), TestContext.Current.CancellationToken);
        await Collector().CollectAsync(Context(), TestContext.Current.CancellationToken);

        Assert.All(_source.Requests, r => Assert.Equal(30, r.HistoryDays));
    }

    [Fact]
    public async Task No_installed_ai_is_not_an_error_writes_nothing_and_keeps_the_backfill_pending()
    {
        AiCollector collector = Collector();

        int written = await collector.CollectAsync(Context(), TestContext.Current.CancellationToken);
        await collector.CollectAsync(Context(), TestContext.Current.CancellationToken);

        Assert.Equal(0, written);
        Assert.Empty(_status.Written);
        Assert.Empty(_daily.Written);
        Assert.All(_source.Requests, r => Assert.Equal(30, r.HistoryDays));
    }

    [Fact]
    public async Task An_unexpected_source_error_becomes_a_collector_exception_with_a_safe_message()
    {
        const string Secret = @"C:\Users\ana\.claude\projects\segredo\chat.jsonl token=fictitious-token";
        _source.Answer = _ => throw new InvalidOperationException(Secret);

        CollectorException exception = await Assert.ThrowsAsync<CollectorException>(
            () => Collector().CollectAsync(Context(), TestContext.Current.CancellationToken));

        Assert.Equal(CollectorErrorKind.ProviderError, exception.Kind);
        Assert.DoesNotContain("ana", exception.Message);
        Assert.DoesNotContain("fictitious-token", exception.Message);
        Assert.DoesNotContain("jsonl", exception.Message);
        Assert.Null(exception.InnerException);
    }

    [Fact]
    public async Task A_collector_exception_from_the_source_passes_through()
    {
        var original = new CollectorException(CollectorErrorKind.NotConfigured, "safe");
        _source.Answer = _ => throw original;

        CollectorException exception = await Assert.ThrowsAsync<CollectorException>(
            () => Collector().CollectAsync(Context(), TestContext.Current.CancellationToken));

        Assert.Same(original, exception);
    }

    [Fact]
    public async Task A_provider_that_failed_does_not_hide_the_others_and_is_reported_by_id_only()
    {
        _source.Answer = _ => new AiUsageSnapshot([Claude()], ["codex"]);

        CollectorException exception = await Assert.ThrowsAsync<CollectorException>(
            () => Collector().CollectAsync(Context(), TestContext.Current.CancellationToken));

        Assert.Equal(CollectorErrorKind.ProviderError, exception.Kind);
        Assert.Equal("Não foi possível ler: codex.", exception.Message);
        Assert.Single(_status.Written); // the one that worked was still saved
        Assert.Equal("claude", _status.Written[0].Provider);
    }

    [Fact]
    public async Task A_database_error_becomes_a_safe_collector_exception()
    {
        _source.Answer = _ => new AiUsageSnapshot([Claude()], []);
        _daily.Failure = new InvalidOperationException("connection failed for user ana with password hunter2");

        CollectorException exception = await Assert.ThrowsAsync<CollectorException>(
            () => Collector().CollectAsync(Context(), TestContext.Current.CancellationToken));

        Assert.DoesNotContain("hunter2", exception.Message);
        Assert.DoesNotContain("ana", exception.Message);
    }

    [Fact]
    public async Task Cancellation_is_not_turned_into_an_error()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Collector().CollectAsync(Context(), cancellation.Token));
    }

    [Fact]
    public async Task The_import_runs_before_the_first_read()
    {
        Directory.CreateDirectory(_folders.MiniInfos);
        await File.WriteAllTextAsync(Path.Combine(_folders.MiniInfos, "ledger.json"), "fictitious", TestContext.Current.CancellationToken);
        _source.Answer = _ =>
        {
            Assert.True(File.Exists(Path.Combine(_folders.Paths.AiDataDir, "ledger.json")));
            return AiUsageSnapshot.Empty;
        };

        await Collector().CollectAsync(Context(), TestContext.Current.CancellationToken);

        Assert.Single(_source.Requests);
    }
}
