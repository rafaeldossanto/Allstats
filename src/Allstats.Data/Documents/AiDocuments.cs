namespace Allstats.Data.Documents;

/// <summary>Tokens of one AI provider on one day (<c>ai_daily</c>). Unique key: (<see cref="Provider"/>, <see cref="Day"/>).</summary>
public sealed record AiDailyDocument
{
    /// <summary>Provider id (for example <c>claude</c>).</summary>
    public string Provider { get; init; } = "";

    /// <summary>The local day, <c>yyyy-MM-dd</c>.</summary>
    public string Day { get; init; } = "";

    /// <summary>Input tokens.</summary>
    public long InputTokens { get; init; }

    /// <summary>Output tokens.</summary>
    public long OutputTokens { get; init; }

    /// <summary>Tokens read from cache.</summary>
    public long CacheReadTokens { get; init; }

    /// <summary>Tokens written to cache.</summary>
    public long CacheWriteTokens { get; init; }

    /// <summary>Total tokens: the sum of the four counters above.</summary>
    public long TotalTokens { get; init; }
}

/// <summary>
/// The latest limits and subscription of one provider (<c>ai_status</c>). Unique key: <see cref="Provider"/>.
/// Every figure is optional because providers report different things.
/// </summary>
public sealed record AiStatusDocument
{
    /// <summary>Provider id.</summary>
    public string Provider { get; init; } = "";

    /// <summary>Use of the 5-hour limit, 0 to 100.</summary>
    public double? FiveHourPercent { get; init; }

    /// <summary>When the 5-hour window resets (UTC).</summary>
    public DateTimeOffset? FiveHourResetsAt { get; init; }

    /// <summary>Use of the weekly limit, 0 to 100.</summary>
    public double? WeeklyPercent { get; init; }

    /// <summary>When the weekly window resets (UTC).</summary>
    public DateTimeOffset? WeeklyResetsAt { get; init; }

    /// <summary>Tokens in the last 5 hours.</summary>
    public long? FiveHourTokens { get; init; }

    /// <summary>Tokens in the last week.</summary>
    public long? WeekTokens { get; init; }

    /// <summary>Tokens in the billing cycle.</summary>
    public long? CycleTokens { get; init; }

    /// <summary>Plan name.</summary>
    public string? SubscriptionName { get; init; }

    /// <summary>Plan price per cycle.</summary>
    public decimal? SubscriptionPrice { get; init; }

    /// <summary>Currency of the price.</summary>
    public string? Currency { get; init; }

    /// <summary>Start of the billing cycle (UTC).</summary>
    public DateTimeOffset? CycleStart { get; init; }

    /// <summary>End of the billing cycle (UTC).</summary>
    public DateTimeOffset? CycleEnd { get; init; }

    /// <summary>Price divided by the cycle's tokens, per million tokens.</summary>
    public decimal? CostPerMillionTokens { get; init; }

    /// <summary>When the collector read this (UTC).</summary>
    public DateTimeOffset UpdatedAt { get; init; }
}
