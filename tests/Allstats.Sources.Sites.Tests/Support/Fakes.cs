using System.Net;
using System.Text;
using System.Text.Json;
using Allstats.Core.Config;
using Allstats.Data.Documents;
using Allstats.Data.Repositories;
using Allstats.Sources.Sites.Uptime;

namespace Allstats.Sources.Sites.Tests.Support;

/// <summary>The fictitious values of the tests. None is a secret or matches anything real.</summary>
internal static class TestValues
{
    public const string Token = "fake-cloudflare-token";
    public const string ZoneTag = "zone-0001-fictitious";
    public const string OtherZoneTag = "zone-0002-fictitious";
    public const string AccountTag = "account-0001-fictitious";
    public const string SiteTag = "sitetag-0001-fictitious";

    /// <summary>Text that must never appear in an error message.</summary>
    public static readonly string[] Forbidden = [Token, ZoneTag, OtherZoneTag, AccountTag, SiteTag, "exemplo.com", "example.com", "graphql"];
}

/// <summary>An in-memory secret store: only what a test sets exists.</summary>
internal sealed class FakeSecretStore : ISecretStore
{
    private readonly Dictionary<SecretKey, string> _values = [];

    public static FakeSecretStore WithToken() => new FakeSecretStore().With(SecretKey.CloudflareApiToken, TestValues.Token);

    public FakeSecretStore With(SecretKey key, string value)
    {
        _values[key] = value;
        return this;
    }

    public SecretValue? Get(SecretKey key) => _values.TryGetValue(key, out string? value) ? new SecretValue(value) : null;

    public void Set(SecretKey key, string value) => _values[key] = value;

    public void Delete(SecretKey key) => _values.Remove(key);

    public bool IsConfigured(SecretKey key) => _values.ContainsKey(key);

    public SecretSource? GetSource(SecretKey key) => _values.ContainsKey(key) ? SecretSource.Vault : null;
}

/// <summary>One GraphQL request the fake saw.</summary>
internal sealed record RecordedGraphQl(string Method, string Path, string? Authorization, string Query, IReadOnlyDictionary<string, string> Variables)
{
    public bool IsZone => Query.Contains("httpRequests1dGroups", StringComparison.Ordinal);

    public bool IsWebAnalytics => Query.Contains("rumPageloadEventsAdaptiveGroups", StringComparison.Ordinal);
}

/// <summary>A fake Cloudflare: one function answers every request, and every request is recorded. Nothing leaves the process.</summary>
internal sealed class FakeCloudflareHandler : HttpMessageHandler
{
    private readonly object _gate = new();
    private readonly List<RecordedGraphQl> _requests = [];

    public Func<RecordedGraphQl, HttpResponseMessage> Respond { get; set; } = _ => Json("""{"data":null,"errors":null}""");

    public IReadOnlyList<RecordedGraphQl> Requests
    {
        get
        {
            lock (_gate)
            {
                return _requests.ToList();
            }
        }
    }

    public static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
        using JsonDocument document = JsonDocument.Parse(body);
        Dictionary<string, string> variables = document.RootElement.GetProperty("variables").EnumerateObject()
            .ToDictionary(p => p.Name, p => p.Value.GetString()!, StringComparer.Ordinal);
        var recorded = new RecordedGraphQl(
            request.Method.Method,
            request.RequestUri!.AbsolutePath,
            request.Headers.Authorization?.ToString(),
            document.RootElement.GetProperty("query").GetString()!,
            variables);
        lock (_gate)
        {
            _requests.Add(recorded);
        }

        return Respond(recorded);
    }
}

/// <summary>A handler that throws, to simulate the network failing.</summary>
internal sealed class ThrowingHandler(Func<CancellationToken, Exception> exception) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        throw exception(cancellationToken);
}

internal sealed class FakeSitesDailyRepository : ISitesDailyRepository
{
    public Dictionary<(string Site, string Day), SitesDailyDocument> Stored { get; } = [];

    public int Upserts { get; private set; }

    public Task<int> UpsertAsync(IReadOnlyCollection<SitesDailyDocument> days, CancellationToken cancellationToken = default)
    {
        Upserts++;
        foreach (SitesDailyDocument day in days)
        {
            Stored[(day.Site, day.Day)] = day;
        }

        return Task.FromResult(days.Count);
    }

    public Task<IReadOnlyList<SitesDailyDocument>> GetRangeAsync(string fromDay, string toDay, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<SitesDailyDocument>>(Stored.Values
            .Where(d => string.CompareOrdinal(d.Day, fromDay) >= 0 && string.CompareOrdinal(d.Day, toDay) <= 0)
            .OrderBy(d => d.Day, StringComparer.Ordinal).ToList());
}

internal sealed class FakeSitesCheckRepository : ISitesCheckRepository
{
    public List<SiteCheckDocument> Stored { get; } = [];

    public Task<int> UpsertAsync(IReadOnlyCollection<SiteCheckDocument> checks, CancellationToken cancellationToken = default)
    {
        lock (Stored)
        {
            Stored.AddRange(checks);
        }

        return Task.FromResult(checks.Count);
    }

    public Task<IReadOnlyList<SiteCheckDocument>> GetSinceAsync(DateTimeOffset since, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<SiteCheckDocument?> GetLatestAsync(string site, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
}

/// <summary>A probe that answers by URL and records what it was asked.</summary>
internal sealed class FakeSiteProbe : ISiteProbe
{
    private readonly object _gate = new();

    public Dictionary<string, SiteProbeResult> Answers { get; } = new(StringComparer.Ordinal);

    public List<Uri> Probed { get; } = [];

    public Task<SiteProbeResult> ProbeAsync(Uri url, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            Probed.Add(url);
        }

        return Task.FromResult(Answers.TryGetValue(url.AbsoluteUri, out SiteProbeResult? result) ? result : new SiteProbeResult(null, null, null));
    }
}
