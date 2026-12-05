namespace Allstats.Core.Overview;

/// <summary>One point of a daily series.</summary>
/// <typeparam name="T">The value type (a missing day is represented by the series, see each record).</typeparam>
/// <param name="Day">The local day, <c>yyyy-MM-dd</c>.</param>
/// <param name="Value">The value of that day.</param>
public sealed record DailyPoint<T>(string Day, T Value);
