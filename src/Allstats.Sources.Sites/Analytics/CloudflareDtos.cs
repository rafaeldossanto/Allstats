using System.Text.Json;
using System.Text.Json.Serialization;

namespace Allstats.Sources.Sites.Analytics;

/// <summary>The GraphQL envelope: <c>data</c> and the <c>errors</c> array. The error messages are never read: they can quote the query.</summary>
internal sealed class GraphQlEnvelope<T>
{
    [JsonPropertyName("data")]
    public T? Data { get; init; }

    [JsonPropertyName("errors")]
    public JsonElement Errors { get; init; }

    /// <summary>Whether <c>errors</c> is a non-empty array.</summary>
    public bool HasErrors => Errors.ValueKind == JsonValueKind.Array && Errors.GetArrayLength() > 0;
}

internal sealed class ZoneAnalyticsData
{
    [JsonPropertyName("viewer")]
    public ZoneViewer? Viewer { get; init; }
}

internal sealed class ZoneViewer
{
    [JsonPropertyName("zones")]
    public List<ZoneNode>? Zones { get; init; }
}

internal sealed class ZoneNode
{
    [JsonPropertyName("httpRequests1dGroups")]
    public List<ZoneDayGroup>? Days { get; init; }
}

internal sealed class ZoneDayGroup
{
    [JsonPropertyName("dimensions")]
    public DateDimension? Dimensions { get; init; }

    [JsonPropertyName("sum")]
    public ZoneSums? Sum { get; init; }

    [JsonPropertyName("uniq")]
    public ZoneUniques? Uniq { get; init; }
}

internal sealed class ZoneSums
{
    [JsonPropertyName("requests")]
    public long? Requests { get; init; }

    [JsonPropertyName("pageViews")]
    public long? PageViews { get; init; }

    [JsonPropertyName("bytes")]
    public long? Bytes { get; init; }
}

internal sealed class ZoneUniques
{
    [JsonPropertyName("uniques")]
    public long? Uniques { get; init; }
}

internal sealed class DateDimension
{
    [JsonPropertyName("date")]
    public string? Date { get; init; }
}

internal sealed class WebAnalyticsData
{
    [JsonPropertyName("viewer")]
    public WebAnalyticsViewer? Viewer { get; init; }
}

internal sealed class WebAnalyticsViewer
{
    [JsonPropertyName("accounts")]
    public List<AccountNode>? Accounts { get; init; }
}

internal sealed class AccountNode
{
    [JsonPropertyName("rumPageloadEventsAdaptiveGroups")]
    public List<WebAnalyticsDayGroup>? Days { get; init; }
}

internal sealed class WebAnalyticsDayGroup
{
    [JsonPropertyName("count")]
    public long? Count { get; init; }

    [JsonPropertyName("sum")]
    public WebAnalyticsSums? Sum { get; init; }

    [JsonPropertyName("dimensions")]
    public DateDimension? Dimensions { get; init; }
}

internal sealed class WebAnalyticsSums
{
    [JsonPropertyName("visits")]
    public long? Visits { get; init; }
}

/// <summary>One day of a zone, as Cloudflare counted it (UTC day).</summary>
internal sealed record ZoneDay(string Day, long Requests, long PageViews, long UniqueVisitors, long Bytes);

/// <summary>One day of a Web Analytics site, as Cloudflare counted it (UTC day).</summary>
internal sealed record WebAnalyticsDay(string Day, long Visits, long PageViews);
