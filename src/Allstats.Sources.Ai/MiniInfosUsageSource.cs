using Allstats.Core.Collection;
using Allstats.Core.Config;
using MiniInfos.Infrastructure.Storage;
using MiniInfos.Providers;
using MiniInfos.Subscriptions;

namespace Allstats.Sources.Ai;

/// <summary>
/// The real <see cref="IAiUsageSource"/>: a thin adapter over the MiniInfos providers and subscriptions code (linked from
/// <c>external/MiniInfos</c>). It only translates: it keeps no logic of its own about tokens or limits.
/// <para>
/// This is the only class that touches MiniInfos types. It does nothing until the first read, and then it points
/// MiniInfos at <see cref="AllstatsPaths.AiDataDir"/> before creating the providers. No test creates it with real
/// providers, because the providers read the owner's chat logs from the user profile.
/// </para>
/// </summary>
public sealed class MiniInfosUsageSource : IAiUsageSource
{
    private readonly AllstatsPaths _paths;
    private readonly Func<IReadOnlyList<IUsageProvider>>? _providerFactory;
    private readonly Lock _gate = new();
    private IReadOnlyList<IUsageProvider>? _providers;

    /// <summary>Creates the adapter over the real providers. No MiniInfos type is touched here.</summary>
    public MiniInfosUsageSource(AllstatsPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        _paths = paths;
    }

    /// <summary>Creates the adapter over the given providers (tests pass fakes, so no real chat log is read).</summary>
    internal MiniInfosUsageSource(AllstatsPaths paths, Func<IReadOnlyList<IUsageProvider>> providerFactory)
        : this(paths)
    {
        _providerFactory = providerFactory;
    }

    /// <inheritdoc />
    public async Task<AiUsageSnapshot> ReadAsync(AiUsageRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        IReadOnlyList<IUsageProvider> providers = await Task.Run(GetProviders, cancellationToken).ConfigureAwait(false);
        TimeProvider time = request.Time;
        DateTimeOffset now = TimeZoneInfo.ConvertTime(time.GetUtcNow(), time.LocalTimeZone);

        ProviderRead[] reads = await Task.WhenAll(providers.Select(p => ReadProviderAsync(p, now, cancellationToken))).ConfigureAwait(false);
        List<ProviderRead> read = reads.Where(r => r.Page is not null).ToList();
        string[] failed = reads.Where(r => r.Failed).Select(r => r.Provider.Id).ToArray();
        if (read.Count == 0)
        {
            return failed.Length == 0 ? AiUsageSnapshot.Empty : new AiUsageSnapshot([], failed);
        }

        Dictionary<string, UsagePage> pages = read.ToDictionary(r => r.Provider.Id, r => r.Page!, StringComparer.Ordinal);
        var store = new SubscriptionStore(Path.Combine(_paths.AiDataDir, AiDataImporter.SubscriptionsFileName));
        SubscriptionDashboard dashboard = SubscriptionDashboard.Build(
            store.All, read.Select(r => r.Provider).ToArray(), id => pages.GetValueOrDefault(id), now);

        AiProviderUsage[] usage = read.Select(r => Map(r.Provider, r.Page!, dashboard, request, now)).ToArray();
        return new AiUsageSnapshot(usage, failed);
    }

    private IReadOnlyList<IUsageProvider> GetProviders()
    {
        lock (_gate)
        {
            if (_providers is not null)
            {
                return _providers;
            }

            if (_providerFactory is not null)
            {
                return _providers = _providerFactory();
            }

            // MiniInfos reads MINIINFOS_DATA_DIR once, into a static, the first time AppPaths is touched: set it first.
            AiDataEnvironment.Apply(_paths);
            if (!SamePath(AppPaths.Data, _paths.AiDataDir))
            {
                throw new CollectorException(
                    CollectorErrorKind.NotConfigured,
                    "O código de IA já foi iniciado com outra pasta de dados; reinicie o Allstats.");
            }

            return _providers = UsageProviders.Create();
        }
    }

    private static async Task<ProviderRead> ReadProviderAsync(IUsageProvider provider, DateTimeOffset now, CancellationToken cancellationToken)
    {
        try
        {
            if (!await Task.Run(provider.IsInstalled, cancellationToken).ConfigureAwait(false))
            {
                return new ProviderRead(provider, null, false);
            }

            // isShown: the account limits (a process or a server call for some providers) are read only for a visible page.
            UsagePage page = await provider.ReadAsync(now, isShown: true, force: false).WaitAsync(cancellationToken).ConfigureAwait(false);

            // Persist the ledger now: MiniInfos saves it at most every 30 s, and flushes it only when it quits.
            await Task.Run(provider.Flush, cancellationToken).ConfigureAwait(false);
            return new ProviderRead(provider, page, false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Not rethrown: one provider failing must not hide the others. Only its id is reported, never the exception.
            return new ProviderRead(provider, null, true);
        }
    }

    private static AiProviderUsage Map(IUsageProvider provider, UsagePage page, SubscriptionDashboard dashboard, AiUsageRequest request, DateTimeOffset now)
    {
        SubscriptionUsage? item = dashboard.Items.FirstOrDefault(i => i.Subscription.ProviderIds.Contains(provider.Id, StringComparer.Ordinal));
        AiSubscriptionReading? subscription = null;
        if (item is not null)
        {
            DateTimeOffset cycleStart = item.Cycle.Start(now);
            subscription = new AiSubscriptionReading(
                item.Subscription.Plan,
                item.Subscription.Price,
                item.Subscription.Currency.ToUpperInvariant(),
                cycleStart.ToUniversalTime(),
                item.Cycle.End(now).ToUniversalTime(),
                provider.TokensSince(cycleStart).Total,
                item.CostPerMillionTokens);
        }

        return new AiProviderUsage(
            provider.Id,
            Limit(page.ShortWindow.Window, now),
            Limit(page.LongWindow.Window, now),
            page.ShortWindow.Tokens.Total,
            page.LongWindow.Tokens.Total,
            Days(provider, request, now),
            subscription);
    }

    /// <summary>A reading whose window has already reset is stale: it is left out, as the MiniInfos dashboard does.</summary>
    private static AiLimitReading? Limit(PlanWindow window, DateTimeOffset now) =>
        window.Limit is { } limit && (limit.ResetsAtTime is not { } reset || reset > now)
            ? new AiLimitReading(limit.PercentUsed, limit.ResetsAtTime?.ToUniversalTime())
            : null;

    /// <summary>
    /// Tokens per local day, newest first, from the ledger's running totals: the tokens counted since a day's midnight,
    /// minus those counted since the next midnight.
    /// </summary>
    private static List<AiDayUsage> Days(IUsageProvider provider, AiUsageRequest request, DateTimeOffset now)
    {
        TimeZoneInfo zone = request.Time.LocalTimeZone;
        DateOnly today = DateOnly.FromDateTime(now.DateTime);
        var since = new TokenCount[request.HistoryDays + 1];
        for (int back = 0; back < since.Length; back++)
        {
            DateTime midnight = today.AddDays(-back).ToDateTime(TimeOnly.MinValue);
            since[back] = provider.TokensSince(new DateTimeOffset(midnight, zone.GetUtcOffset(midnight)));
        }

        var days = new List<AiDayUsage>(since.Length);
        for (int back = 0; back < since.Length; back++)
        {
            TokenCount later = back == 0 ? default : since[back - 1];
            days.Add(new AiDayUsage(DayKey.ToText(today.AddDays(-back)), Difference(since[back], later)));
        }

        return days;
    }

    private static AiTokens Difference(TokenCount from, TokenCount minus) => new(
        Math.Max(0, from.Input - minus.Input),
        Math.Max(0, from.Output - minus.Output),
        Math.Max(0, from.CacheRead - minus.CacheRead),
        Math.Max(0, from.CacheWrite - minus.CacheWrite));

    private static bool SamePath(string left, string right) =>
        string.Equals(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(left)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(right)),
            StringComparison.OrdinalIgnoreCase);

    private sealed record ProviderRead(IUsageProvider Provider, UsagePage? Page, bool Failed);
}
