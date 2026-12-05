using Allstats.Core.Config;

namespace Allstats.Core.Collection;

/// <summary>Why a collection started.</summary>
public enum CollectionTrigger
{
    /// <summary>The scheduler's interval elapsed (or the app just started).</summary>
    Scheduled,

    /// <summary>The user asked for "refresh now".</summary>
    Manual,
}

/// <summary>What a collector gets for one run.</summary>
/// <param name="Settings">The settings at the start of the run.</param>
/// <param name="Time">The time provider; use it for every instant and for <see cref="DayKey"/>.</param>
/// <param name="StartedAt">The UTC instant the run started.</param>
/// <param name="Trigger">Why it started.</param>
public sealed record CollectionContext(AllstatsSettings Settings, TimeProvider Time, DateTimeOffset StartedAt, CollectionTrigger Trigger)
{
    /// <summary>Today's local day (<c>yyyy-MM-dd</c>).</summary>
    public string Today => DayKey.Today(Time);
}

/// <summary>
/// Reads one source and writes it to MongoDB. Collectors are registered in DI as <see cref="ICollector"/>;
/// the <see cref="CollectorScheduler"/> runs them. A collector must be safe to run repeatedly (upserts), must honor the
/// cancellation token, and reports problems with <see cref="CollectorException"/>.
/// </summary>
public interface ICollector
{
    /// <summary>One of <see cref="SourceIds"/>.</summary>
    string SourceId { get; }

    /// <summary>The interval used when <c>settings.json</c> does not set one.</summary>
    TimeSpan DefaultInterval { get; }

    /// <summary>Runs one collection and returns how many items it wrote.</summary>
    /// <exception cref="CollectorException">The source failed for a known reason.</exception>
    Task<int> CollectAsync(CollectionContext context, CancellationToken cancellationToken);
}
