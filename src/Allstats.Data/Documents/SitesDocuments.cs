namespace Allstats.Data.Documents;

/// <summary>Analytics of one site on one day (<c>sites_daily</c>). Unique key: (<see cref="Site"/>, <see cref="Day"/>).</summary>
public sealed record SitesDailyDocument
{
    /// <summary>The site id from settings.</summary>
    public string Site { get; init; } = "";

    /// <summary>The local day, <c>yyyy-MM-dd</c>.</summary>
    public string Day { get; init; } = "";

    /// <summary>Visits.</summary>
    public long? Visits { get; init; }

    /// <summary>Page views.</summary>
    public long? PageViews { get; init; }

    /// <summary>Requests (zone analytics).</summary>
    public long? Requests { get; init; }

    /// <summary>Unique visitors.</summary>
    public long? UniqueVisitors { get; init; }

    /// <summary>Bytes served.</summary>
    public long? Bytes { get; init; }
}

/// <summary>
/// An availability check (<c>sites_checks</c>). Unique key: (<see cref="Site"/>, <see cref="At"/>);
/// expires 30 days after <see cref="At"/> (TTL index).
/// </summary>
public sealed record SiteCheckDocument
{
    /// <summary>The site id from settings.</summary>
    public string Site { get; init; } = "";

    /// <summary>When the check ran (UTC).</summary>
    public DateTimeOffset At { get; init; }

    /// <summary>Whether the site answered successfully.</summary>
    public bool IsUp { get; init; }

    /// <summary>HTTP status of the answer.</summary>
    public int? HttpStatus { get; init; }

    /// <summary>Response time in milliseconds.</summary>
    public int? LatencyMs { get; init; }

    /// <summary>Days until the TLS certificate expires.</summary>
    public int? CertificateDaysLeft { get; init; }
}
