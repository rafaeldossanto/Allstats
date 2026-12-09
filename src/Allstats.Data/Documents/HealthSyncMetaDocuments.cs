using Allstats.Core.Collection;
using MongoDB.Bson.Serialization.Attributes;

namespace Allstats.Data.Documents;

/// <summary>
/// The health metrics of one day (<c>health_daily</c>). Unique key: <see cref="Day"/>. Every metric is optional.
/// Values are personal data: never log them.
/// </summary>
public sealed record HealthDailyDocument
{
    /// <summary>The local day, <c>yyyy-MM-dd</c>.</summary>
    public string Day { get; init; } = "";

    /// <summary>Steps.</summary>
    public int? Steps { get; init; }

    /// <summary>Minutes in an active zone.</summary>
    public int? ActiveZoneMinutes { get; init; }

    /// <summary>Resting heart rate, bpm.</summary>
    public int? RestingHeartRate { get; init; }

    /// <summary>Heart rate variability, ms.</summary>
    public double? HeartRateVariabilityMs { get; init; }

    /// <summary>Blood oxygen saturation, percent.</summary>
    public double? Spo2Percent { get; init; }

    /// <summary>Sleep duration, minutes.</summary>
    public int? SleepMinutes { get; init; }

    /// <summary>Start of the main sleep (UTC).</summary>
    public DateTimeOffset? SleepStart { get; init; }

    /// <summary>End of the main sleep (UTC).</summary>
    public DateTimeOffset? SleepEnd { get; init; }

    /// <summary>Main sleep: minutes from bedtime to wake time.</summary>
    public int? SleepInBedMinutes { get; init; }

    /// <summary>Main sleep: minutes in deep sleep.</summary>
    public int? SleepDeepMinutes { get; init; }

    /// <summary>Main sleep: minutes in light sleep.</summary>
    public int? SleepLightMinutes { get; init; }

    /// <summary>Main sleep: minutes in REM sleep.</summary>
    public int? SleepRemMinutes { get; init; }

    /// <summary>Main sleep: minutes awake.</summary>
    public int? SleepAwakeMinutes { get; init; }

    /// <summary>Main sleep: minutes to fall asleep.</summary>
    public int? SleepToFallAsleepMinutes { get; init; }

    /// <summary>Weight, kg.</summary>
    public double? WeightKg { get; init; }

    /// <summary>Distance, km.</summary>
    public double? DistanceKm { get; init; }
}

/// <summary>
/// One collector execution (<c>sync_runs</c>). Unique key: (<see cref="Source"/>, <see cref="StartedAt"/>);
/// expires 90 days after <see cref="StartedAt"/> (TTL index). The message is always a safe message.
/// </summary>
public sealed record SyncRunDocument
{
    /// <summary>One of <see cref="SourceIds"/>.</summary>
    public string Source { get; init; } = "";

    /// <summary>UTC start.</summary>
    public DateTimeOffset StartedAt { get; init; }

    /// <summary>UTC end.</summary>
    public DateTimeOffset FinishedAt { get; init; }

    /// <summary>How it ended.</summary>
    public SyncRunStatus Status { get; init; }

    /// <summary>Error category, when it did not end well.</summary>
    public CollectorErrorKind? ErrorKind { get; init; }

    /// <summary>Safe message, without data.</summary>
    public string? Message { get; init; }

    /// <summary>Items the collector reported writing.</summary>
    public int ItemsWritten { get; init; }

    /// <summary>Which process ran it (<c>app:&lt;id&gt;</c> or <c>worker:&lt;id&gt;</c>); absent on older runs.</summary>
    [BsonIgnoreIfNull]
    public string? Holder { get; init; }
}

/// <summary>The lease of one source (<c>collector_leases</c>); see <c>ICollectorLeaseStore</c>.</summary>
public sealed record CollectorLeaseDocument
{
    /// <summary>The source id.</summary>
    [BsonId]
    public string Source { get; init; } = "";

    /// <summary>The process that holds it.</summary>
    public string Holder { get; init; } = "";

    /// <summary>When it lapses unless renewed.</summary>
    public DateTimeOffset ExpiresAt { get; init; }
}

/// <summary>A sign-out the app asked the server worker to do (<c>sign_out_requests</c>); see <c>ISignOutRequestStore</c>.</summary>
public sealed record SignOutRequestDocument
{
    /// <summary>The request id.</summary>
    [BsonId]
    public string Id { get; init; } = "";

    /// <summary>The source whose login to forget.</summary>
    public string Source { get; init; } = "";

    /// <summary>When the app asked.</summary>
    public DateTimeOffset RequestedAt { get; init; }

    /// <summary>What the worker did.</summary>
    public SignOutOutcome Outcome { get; init; }

    /// <summary>When the worker recorded the outcome.</summary>
    public DateTimeOffset? CompletedAt { get; init; }
}

/// <summary>A metadata entry (<c>meta</c>). The data key mark has <see cref="Id"/> <c>dataKey</c>.</summary>
public sealed record MetaDocument
{
    /// <summary>Entry id.</summary>
    [BsonId]
    public string Id { get; init; } = "";

    /// <summary>Fingerprint of the data key (first 8 bytes of its SHA-256, hex).</summary>
    public string? Fingerprint { get; init; }

    /// <summary>When the entry was created (UTC).</summary>
    public DateTimeOffset CreatedAt { get; init; }
}
