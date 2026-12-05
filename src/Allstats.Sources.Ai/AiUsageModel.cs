namespace Allstats.Sources.Ai;

/// <summary>Token counters of one provider over some period.</summary>
/// <param name="Input">Input tokens.</param>
/// <param name="Output">Output tokens.</param>
/// <param name="CacheRead">Tokens read from cache.</param>
/// <param name="CacheWrite">Tokens written to cache.</param>
public readonly record struct AiTokens(long Input, long Output, long CacheRead, long CacheWrite)
{
    /// <summary>The sum of the four counters.</summary>
    public long Total => Input + Output + CacheRead + CacheWrite;
}

/// <summary>One limit window as the account reports it.</summary>
/// <param name="PercentUsed">Use of the window, 0 to 100.</param>
/// <param name="ResetsAt">When the window resets (UTC), if known.</param>
public sealed record AiLimitReading(double PercentUsed, DateTimeOffset? ResetsAt);

/// <summary>The tokens of one local day (<see cref="Day"/> is <c>yyyy-MM-dd</c>).</summary>
public sealed record AiDayUsage(string Day, AiTokens Tokens);

/// <summary>The subscription that pays for a provider, in its current billing cycle.</summary>
/// <param name="Plan">Plan name, as the owner declared it.</param>
/// <param name="Price">What one charge costs.</param>
/// <param name="Currency">ISO 4217 code.</param>
/// <param name="CycleStart">Start of the current billing cycle (UTC).</param>
/// <param name="CycleEnd">End of the current billing cycle (UTC).</param>
/// <param name="CycleTokens">Tokens of this provider counted in the cycle.</param>
/// <param name="CostPerMillionTokens">Cost of a million tokens of the plan's cycle so far; <c>null</c> before any token.</param>
public sealed record AiSubscriptionReading(
    string Plan,
    decimal Price,
    string Currency,
    DateTimeOffset CycleStart,
    DateTimeOffset CycleEnd,
    long CycleTokens,
    decimal? CostPerMillionTokens);

/// <summary>Everything read from one installed provider.</summary>
/// <param name="ProviderId">Provider id (<c>claude</c>, <c>codex</c>, <c>gemini</c>, <c>kimi</c>, <c>antigravity</c>).</param>
/// <param name="FiveHour">The short window's reading, when the account reports one that has not reset yet.</param>
/// <param name="Weekly">The long window's reading, likewise.</param>
/// <param name="FiveHourTokens">Tokens counted in the short window.</param>
/// <param name="WeekTokens">Tokens counted in the long window.</param>
/// <param name="Days">Tokens per local day, newest first, for the requested history.</param>
/// <param name="Subscription">The subscription, if the owner declared one for this provider.</param>
public sealed record AiProviderUsage(
    string ProviderId,
    AiLimitReading? FiveHour,
    AiLimitReading? Weekly,
    long FiveHourTokens,
    long WeekTokens,
    IReadOnlyList<AiDayUsage> Days,
    AiSubscriptionReading? Subscription);

/// <summary>What the collector asks of a source.</summary>
/// <param name="Time">The clock and the local time zone that define "today".</param>
/// <param name="HistoryDays">How many days before today to include besides today (0 = today only).</param>
public sealed record AiUsageRequest(TimeProvider Time, int HistoryDays);

/// <summary>What a source answers.</summary>
/// <param name="Providers">The installed providers that were read. Empty when none is installed.</param>
/// <param name="FailedProviders">Ids of the providers that failed to read (ids only: they are constants, never data).</param>
public sealed record AiUsageSnapshot(IReadOnlyList<AiProviderUsage> Providers, IReadOnlyList<string> FailedProviders)
{
    /// <summary>No provider installed, nothing failed.</summary>
    public static AiUsageSnapshot Empty { get; } = new([], []);
}
