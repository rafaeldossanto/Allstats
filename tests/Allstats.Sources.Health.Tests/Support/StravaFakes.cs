using System.Globalization;
using System.Net;
using Allstats.Core.Collection;
using Allstats.Core.Config;
using Allstats.Core.Overview;
using Allstats.Data.Documents;
using Allstats.Data.Repositories;
using Allstats.Sources.Health.Strava;
using Microsoft.Extensions.Time.Testing;

namespace Allstats.Sources.Health.Tests.Support;

/// <summary>Fictitious Strava JSON: invented names, ids, places and numbers.</summary>
internal static class StravaJson
{
    public const string Athlete = """{"id":7,"firstname":"Ana","lastname":"Exemplo","shoes":[{"id":"g1","name":"Tênis Exemplo","distance":321000.0,"retired":false}],"bikes":[]}""";

    public const string Stats = """{"ytd_run_totals":{"count":2,"distance":20000.0}}""";

    public const string Zones = """{"heart_rate":{"custom_zones":false,"zones":[{"min":0,"max":120},{"min":120,"max":150}]}}""";

    public static string Run(long id = 101, string startUtc = "2026-03-18T09:30:00Z", string startLocal = "2026-03-18T06:30:00Z", string name = "Corrida da Ana") =>
        $$$"""{"id":{{{id}}},"name":"{{{name}}}","sport_type":"Run","type":"Run","start_date":"{{{startUtc}}}","start_date_local":"{{{startLocal}}}","distance":10012.5,"moving_time":3000,"elapsed_time":3100,"total_elevation_gain":55.2,"average_speed":3.337,"max_speed":5.1,"average_heartrate":152.3,"max_heartrate":178.0,"average_cadence":84.5,"suffer_score":64.0,"manual":false,"trainer":false,"commute":false,"gear_id":"g1","pr_count":1,"achievement_count":2,"kudos_count":3,"map":{"summary_polyline":"fake_polyline_0001"}}""";

    public static string Gym(long id = 102, string startUtc = "2026-03-19T21:00:00Z") =>
        $$"""{"id":{{id}},"name":"Musculação","sport_type":"WeightTraining","type":"WeightTraining","start_date":"{{startUtc}}","start_date_local":"{{startUtc}}","distance":0.0,"moving_time":2700,"elapsed_time":2900,"total_elevation_gain":0,"manual":true}""";

    public static string Detail(long id) =>
        $$"""{"id":{{id}},"calories":720.5,"device_name":"Relógio Exemplo","best_efforts":[{"name":"1k","distance":1000,"elapsed_time":270},{"name":"5k","distance":5000,"elapsed_time":1420},{"name":"bad","distance":1,"elapsed_time":0}],"splits_metric":[{"split":1,"distance":1000.0,"moving_time":295}]}""";

    public const string Streams = """{"heartrate":{"data":[140,141,142],"series_type":"time","original_size":3,"resolution":"high"},"latlng":{"data":[[-10.0,-20.0],[-10.0001,-20.0001],[-10.0002,-20.0002]]},"time":{"data":[0,1,2]}}""";

    public static string List(params string[] activities) => "[" + string.Join(',', activities) + "]";

    public static HttpResponseMessage Token(DateTimeOffset now, string refreshToken = TestValues.NewRefreshToken) =>
        FakeGoogleHandler.Json($$$"""{"token_type":"Bearer","access_token":"{{{TestValues.AccessToken}}}","expires_at":{{{now.AddHours(6).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)}}},"expires_in":21600,"refresh_token":"{{{refreshToken}}}","athlete":{"id":7}}""");
}

internal sealed class FakeStravaActivityRepository : IStravaActivityRepository
{
    public sealed class Entry
    {
        public required StravaActivityData Summary { get; set; }

        public StravaActivityDetailData? Detail { get; set; }

        public bool HasStreams { get; set; }
    }

    public Dictionary<long, Entry> Stored { get; } = [];

    public Task<int> UpsertSummariesAsync(IReadOnlyCollection<StravaActivityData> activities, CancellationToken cancellationToken = default)
    {
        foreach (StravaActivityData a in activities)
        {
            if (Stored.TryGetValue(a.ActivityId, out Entry? entry))
            {
                entry.Summary = a;
            }
            else
            {
                Stored[a.ActivityId] = new Entry { Summary = a };
            }
        }

        return Task.FromResult(activities.Count);
    }

    public Task SaveDetailAsync(StravaActivityDetailData detail, CancellationToken cancellationToken = default)
    {
        if (Stored.TryGetValue(detail.ActivityId, out Entry? entry))
        {
            entry.Detail = detail;
        }

        return Task.CompletedTask;
    }

    public Task MarkStreamsReadAsync(long activityId, CancellationToken cancellationToken = default)
    {
        if (Stored.TryGetValue(activityId, out Entry? entry))
        {
            entry.HasStreams = true;
        }

        return Task.CompletedTask;
    }

    public Task<DateTimeOffset?> GetLatestStartAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(Stored.Count == 0 ? null : (DateTimeOffset?)Stored.Values.Max(e => e.Summary.Start));

    public Task<IReadOnlyList<long>> GetIdsStartedFromAsync(DateTimeOffset from, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<long>>(Stored.Values.Where(e => e.Summary.Start >= from).Select(e => e.Summary.ActivityId).ToList());

    public Task<IReadOnlyList<(long Id, bool NeedsDetail, bool NeedsStreams, bool Manual)>> GetPendingAsync(int limit, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<(long, bool, bool, bool)>>(Stored.Values
            .Where(e => e.Detail is null || !e.HasStreams)
            .OrderByDescending(e => e.Summary.Start)
            .Take(limit)
            .Select(e => (e.Summary.ActivityId, e.Detail is null, !e.HasStreams, e.Summary.Manual))
            .ToList());

    public Task<int> DeleteAsync(IReadOnlyCollection<long> activityIds, CancellationToken cancellationToken = default) =>
        Task.FromResult(activityIds.Count(Stored.Remove));

    public Task<IReadOnlyList<TrainingActivity>> GetFromDayAsync(string fromDay, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<TrainingActivity>> GetLatestAsync(int count, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<TrainingDaySport>> GetDaySportsAsync(CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<TrainingRecord>> GetRunBestEffortsAsync(CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<int> CountAsync(CancellationToken cancellationToken = default) => Task.FromResult(Stored.Count);

    public Task<StravaStoredActivity?> GetAsync(long activityId, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
}

internal sealed class FakeStravaStreamsRepository : IStravaStreamsRepository
{
    public Dictionary<long, StravaStreamsData> Stored { get; } = [];

    public Task UpsertAsync(StravaStreamsData streams, CancellationToken cancellationToken = default)
    {
        Stored[streams.ActivityId] = streams;
        return Task.CompletedTask;
    }

    public Task<StravaStreamsData?> GetAsync(long activityId, CancellationToken cancellationToken = default) =>
        Task.FromResult(Stored.GetValueOrDefault(activityId));

    public Task DeleteAsync(IReadOnlyCollection<long> activityIds, CancellationToken cancellationToken = default)
    {
        foreach (long id in activityIds)
        {
            Stored.Remove(id);
        }

        return Task.CompletedTask;
    }
}

internal sealed class FakeStravaAthleteRepository : IStravaAthleteRepository
{
    public StravaAthleteData? Stored { get; private set; }

    public Task SaveAsync(StravaAthleteData athlete, CancellationToken cancellationToken = default)
    {
        Stored = athlete;
        return Task.CompletedTask;
    }

    public Task<StravaAthleteData?> GetAsync(CancellationToken cancellationToken = default) => Task.FromResult(Stored);
}

/// <summary>The Strava side wired by hand over a fake Strava (the same recording handler), a fake clock and in-memory stores.</summary>
internal sealed class StravaRig : IDisposable
{
    public StravaRig(FakeSecretStore? secrets = null, DateTimeOffset? now = null)
    {
        Secrets = secrets ?? Configured();
        Time = new FakeTimeProvider(now ?? new DateTimeOffset(2026, 3, 20, 12, 0, 0, TimeSpan.Zero));
        Time.SetLocalTimeZone(TimeZoneInfo.Utc);
        Handler = new FakeGoogleHandler { Respond = Default };
        Oauth = new StravaOAuthClient(new HttpClient(Handler), Time);
        Tokens = new StravaAccessTokenProvider(Secrets, Oauth, Time);
        Client = new StravaClient(new HttpClient(Handler) { BaseAddress = StravaClient.BaseAddress }, Tokens, new NoPacer(), Time);
        Collector = new StravaCollector(Client, Tokens, Activities, Streams, Athlete, Runs);
    }

    public FakeSecretStore Secrets { get; }

    public FakeTimeProvider Time { get; }

    public FakeGoogleHandler Handler { get; }

    public StravaOAuthClient Oauth { get; }

    public StravaAccessTokenProvider Tokens { get; }

    public StravaClient Client { get; }

    public FakeStravaActivityRepository Activities { get; } = new();

    public FakeStravaStreamsRepository Streams { get; } = new();

    public FakeStravaAthleteRepository Athlete { get; } = new();

    public FakeSyncRunStore Runs { get; } = new();

    public StravaCollector Collector { get; }

    /// <summary>What the list endpoint answers (page 1; later pages are empty).</summary>
    public string ActivityList { get; set; } = StravaJson.List(StravaJson.Run(), StravaJson.Gym());

    public IReadOnlyList<RecordedRequest> Api => Handler.Requests.Where(r => r.Host == "www.strava.com" && r.Path.StartsWith("/api/v3/", StringComparison.Ordinal)).ToList();

    public IReadOnlyList<RecordedRequest> TokenCalls => Handler.Requests.Where(r => r.Path == "/oauth/token").ToList();

    public static FakeSecretStore Configured(bool refreshToken = true)
    {
        var store = new FakeSecretStore().With(SecretKey.StravaClientId, TestValues.ClientId).With(SecretKey.StravaClientSecret, TestValues.ClientSecret);
        return refreshToken ? store.With(SecretKey.StravaRefreshToken, TestValues.RefreshToken) : store;
    }

    public CollectionContext Context() => new(new AllstatsSettings(), Time, Time.GetUtcNow(), CollectionTrigger.Scheduled);

    public HttpResponseMessage Default(RecordedRequest request) => request.Path switch
    {
        "/oauth/token" => StravaJson.Token(Time.GetUtcNow()),
        "/oauth/deauthorize" => FakeGoogleHandler.Json("{}"),
        "/api/v3/athlete" => FakeGoogleHandler.Json(StravaJson.Athlete),
        "/api/v3/athletes/7/stats" => FakeGoogleHandler.Json(StravaJson.Stats),
        "/api/v3/athlete/zones" => FakeGoogleHandler.Json(StravaJson.Zones),
        "/api/v3/athlete/activities" => FakeGoogleHandler.Json(request.Uri.Query.Contains("page=1&", StringComparison.Ordinal) ? ActivityList : "[]"),
        var p when p.EndsWith("/streams", StringComparison.Ordinal) => FakeGoogleHandler.Json(StravaJson.Streams),
        var p when p.StartsWith("/api/v3/activities/", StringComparison.Ordinal) => FakeGoogleHandler.Json(StravaJson.Detail(long.Parse(p["/api/v3/activities/".Length..], CultureInfo.InvariantCulture))),
        _ => FakeGoogleHandler.Json("{}", HttpStatusCode.NotFound),
    };

    public void Dispose() => Tokens.Dispose();
}
