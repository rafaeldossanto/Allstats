using Allstats.Core.Overview;
using Allstats.Core.Security;
using Allstats.Data.Documents;
using MongoDB.Driver;

namespace Allstats.Data.Repositories;

/// <summary>
/// An activity as the list endpoint gives it, in plain text, as the collector writes it. <see cref="Name"/> and
/// <see cref="SummaryJson"/> are personal data (the JSON holds the route): never log them.
/// </summary>
/// <param name="ActivityId">Strava's activity id.</param>
/// <param name="Day">The local day it started.</param>
/// <param name="Start">When it started, UTC.</param>
/// <param name="SportType">Strava's sport type.</param>
/// <param name="Name">The name.</param>
/// <param name="SummaryJson">The activity's JSON object.</param>
public sealed record StravaActivityData(long ActivityId, string Day, DateTimeOffset Start, string SportType, string? Name, string SummaryJson)
{
    /// <summary>Distance, meters.</summary>
    public double? DistanceMeters { get; init; }

    /// <summary>Time in motion, seconds.</summary>
    public int? MovingSeconds { get; init; }

    /// <summary>Total time, seconds.</summary>
    public int? ElapsedSeconds { get; init; }

    /// <summary>Elevation gain, meters.</summary>
    public double? ElevationGainMeters { get; init; }

    /// <summary>Average speed, m/s.</summary>
    public double? AverageSpeed { get; init; }

    /// <summary>Maximum speed, m/s.</summary>
    public double? MaxSpeed { get; init; }

    /// <summary>Average heart rate, bpm.</summary>
    public double? AverageHeartRate { get; init; }

    /// <summary>Maximum heart rate, bpm.</summary>
    public double? MaxHeartRate { get; init; }

    /// <summary>Average cadence.</summary>
    public double? AverageCadence { get; init; }

    /// <summary>Average power, watts.</summary>
    public double? AverageWatts { get; init; }

    /// <summary>Work, kilojoules.</summary>
    public double? Kilojoules { get; init; }

    /// <summary>Relative effort.</summary>
    public double? RelativeEffort { get; init; }

    /// <summary>Indoor.</summary>
    public bool Trainer { get; init; }

    /// <summary>Commute.</summary>
    public bool Commute { get; init; }

    /// <summary>Entered by hand.</summary>
    public bool Manual { get; init; }

    /// <summary>The gear's id.</summary>
    public string? GearId { get; init; }

    /// <summary>Personal records.</summary>
    public int? PrCount { get; init; }

    /// <summary>Achievements.</summary>
    public int? AchievementCount { get; init; }

    /// <summary>Kudos.</summary>
    public int? KudosCount { get; init; }
}

/// <summary>What the detail endpoint adds to an activity. <see cref="DetailJson"/> is personal data: never log it.</summary>
/// <param name="ActivityId">Strava's activity id.</param>
/// <param name="DetailJson">The detail's JSON object.</param>
/// <param name="Calories">Calories.</param>
/// <param name="BestEfforts">The best efforts of a run.</param>
public sealed record StravaActivityDetailData(long ActivityId, string DetailJson, double? Calories, IReadOnlyList<StravaBestEffortDocument> BestEfforts);

/// <summary>A stored activity, decrypted.</summary>
/// <param name="Activity">The fields the screen uses.</param>
/// <param name="SummaryJson">The list endpoint's JSON.</param>
/// <param name="DetailJson">The detail's JSON, when read.</param>
public sealed record StravaStoredActivity(TrainingActivity Activity, string SummaryJson, string? DetailJson);

/// <summary>The streams of one activity, plain, as the collector writes them. Never log <see cref="StreamsJson"/> (it holds the route).</summary>
/// <param name="ActivityId">Strava's activity id.</param>
/// <param name="Types">The stream types present.</param>
/// <param name="Count">Samples per stream.</param>
/// <param name="StreamsJson">The JSON object of the streams, by type.</param>
public sealed record StravaStreamsData(long ActivityId, IReadOnlyList<string> Types, int Count, string StreamsJson);

/// <summary>The athlete's JSON documents, plain. Never log them.</summary>
/// <param name="UpdatedAt">When they were read.</param>
/// <param name="AthleteJson">The profile, with shoes and bikes.</param>
/// <param name="StatsJson">The totals.</param>
/// <param name="ZonesJson">The zones.</param>
public sealed record StravaAthleteData(DateTimeOffset UpdatedAt, string AthleteJson, string? StatsJson, string? ZonesJson);

/// <summary>Strava activities (<c>strava_activities</c>), encrypted at this boundary.</summary>
public interface IStravaActivityRepository
{
    /// <summary>
    /// Inserts or updates activities from the list endpoint. An activity already stored keeps its detail and streams flags;
    /// only the list fields change. Returns the number submitted.
    /// </summary>
    Task<int> UpsertSummariesAsync(IReadOnlyCollection<StravaActivityData> activities, CancellationToken cancellationToken = default);

    /// <summary>Stores the detail of an activity already stored.</summary>
    Task SaveDetailAsync(StravaActivityDetailData detail, CancellationToken cancellationToken = default);

    /// <summary>Marks the streams of an activity as read (whether or not there were any).</summary>
    Task MarkStreamsReadAsync(long activityId, CancellationToken cancellationToken = default);

    /// <summary>The newest start stored, or <c>null</c> when there is none.</summary>
    Task<DateTimeOffset?> GetLatestStartAsync(CancellationToken cancellationToken = default);

    /// <summary>The ids of the activities that started at or after <paramref name="from"/>.</summary>
    Task<IReadOnlyList<long>> GetIdsStartedFromAsync(DateTimeOffset from, CancellationToken cancellationToken = default);

    /// <summary>Up to <paramref name="limit"/> activities still missing the detail or the streams, newest first: (id, needs detail, needs streams).</summary>
    Task<IReadOnlyList<(long Id, bool NeedsDetail, bool NeedsStreams, bool Manual)>> GetPendingAsync(int limit, CancellationToken cancellationToken = default);

    /// <summary>Deletes activities (and their streams are deleted by the caller). Returns how many were deleted.</summary>
    Task<int> DeleteAsync(IReadOnlyCollection<long> activityIds, CancellationToken cancellationToken = default);

    /// <summary>The activities from <paramref name="fromDay"/> on, newest first, with the name decrypted.</summary>
    Task<IReadOnlyList<TrainingActivity>> GetFromDayAsync(string fromDay, CancellationToken cancellationToken = default);

    /// <summary>The latest <paramref name="count"/> activities, newest first.</summary>
    Task<IReadOnlyList<TrainingActivity>> GetLatestAsync(int count, CancellationToken cancellationToken = default);

    /// <summary>Every activity's day, sport and time in motion, for the streak (nothing encrypted is read).</summary>
    Task<IReadOnlyList<TrainingDaySport>> GetDaySportsAsync(CancellationToken cancellationToken = default);

    /// <summary>Every best effort of every run (no names, no routes).</summary>
    Task<IReadOnlyList<TrainingRecord>> GetRunBestEffortsAsync(CancellationToken cancellationToken = default);

    /// <summary>How many activities are stored.</summary>
    Task<int> CountAsync(CancellationToken cancellationToken = default);

    /// <summary>One activity with its JSON, decrypted, or <c>null</c>.</summary>
    Task<StravaStoredActivity?> GetAsync(long activityId, CancellationToken cancellationToken = default);
}

/// <summary>Strava streams (<c>strava_streams</c>), encrypted at this boundary.</summary>
public interface IStravaStreamsRepository
{
    /// <summary>Encrypts and stores the streams of an activity (replacing earlier ones).</summary>
    Task UpsertAsync(StravaStreamsData streams, CancellationToken cancellationToken = default);

    /// <summary>The decrypted streams of an activity, or <c>null</c>.</summary>
    Task<StravaStreamsData?> GetAsync(long activityId, CancellationToken cancellationToken = default);

    /// <summary>Deletes the streams of these activities.</summary>
    Task DeleteAsync(IReadOnlyCollection<long> activityIds, CancellationToken cancellationToken = default);
}

/// <summary>The Strava athlete (<c>strava_athlete</c>), encrypted at this boundary.</summary>
public interface IStravaAthleteRepository
{
    /// <summary>Encrypts and stores the athlete.</summary>
    Task SaveAsync(StravaAthleteData athlete, CancellationToken cancellationToken = default);

    /// <summary>The decrypted athlete, or <c>null</c> when none was read.</summary>
    Task<StravaAthleteData?> GetAsync(CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="IStravaActivityRepository" />
public sealed class StravaActivityRepository : RepositoryBase<StravaActivityDocument>, IStravaActivityRepository
{
    /// <summary>Encryption context of the name.</summary>
    public const string NameContext = "strava_activities.name";

    /// <summary>Encryption context of the list JSON.</summary>
    public const string SummaryContext = "strava_activities.summary";

    /// <summary>Encryption context of the detail JSON.</summary>
    public const string DetailContext = "strava_activities.detail";

    private static readonly FilterDefinitionBuilder<StravaActivityDocument> F = Builders<StravaActivityDocument>.Filter;
    private static readonly UpdateDefinitionBuilder<StravaActivityDocument> U = Builders<StravaActivityDocument>.Update;

    private readonly IFieldProtector _protector;

    /// <summary>Creates the repository.</summary>
    public StravaActivityRepository(AllstatsDatabase database, IFieldProtector protector)
        : base(database, CollectionNames.StravaActivities)
    {
        _protector = protector;
    }

    /// <inheritdoc />
    public async Task<int> UpsertSummariesAsync(IReadOnlyCollection<StravaActivityData> activities, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(activities);
        if (activities.Count == 0)
        {
            return 0;
        }

        var models = activities.Select(a => new UpdateOneModel<StravaActivityDocument>(
            F.Eq(d => d.ActivityId, a.ActivityId),
            U.Combine(
                U.Set(d => d.Day, a.Day),
                U.Set(d => d.Start, a.Start),
                U.Set(d => d.SportType, a.SportType),
                U.Set(d => d.NameCipher, a.Name is null ? null : _protector.Protect(a.Name, NameContext)),
                U.Set(d => d.DistanceMeters, a.DistanceMeters),
                U.Set(d => d.MovingSeconds, a.MovingSeconds),
                U.Set(d => d.ElapsedSeconds, a.ElapsedSeconds),
                U.Set(d => d.ElevationGainMeters, a.ElevationGainMeters),
                U.Set(d => d.AverageSpeed, a.AverageSpeed),
                U.Set(d => d.MaxSpeed, a.MaxSpeed),
                U.Set(d => d.AverageHeartRate, a.AverageHeartRate),
                U.Set(d => d.MaxHeartRate, a.MaxHeartRate),
                U.Set(d => d.AverageCadence, a.AverageCadence),
                U.Set(d => d.AverageWatts, a.AverageWatts),
                U.Set(d => d.Kilojoules, a.Kilojoules),
                U.Set(d => d.RelativeEffort, a.RelativeEffort),
                U.Set(d => d.Trainer, a.Trainer),
                U.Set(d => d.Commute, a.Commute),
                U.Set(d => d.Manual, a.Manual),
                U.Set(d => d.GearId, a.GearId),
                U.Set(d => d.PrCount, a.PrCount),
                U.Set(d => d.AchievementCount, a.AchievementCount),
                U.Set(d => d.KudosCount, a.KudosCount),
                U.Set(d => d.SummaryCipher, _protector.Protect(a.SummaryJson, SummaryContext)),
                U.SetOnInsert(d => d.HasDetail, false),
                U.SetOnInsert(d => d.HasStreams, false)))
        { IsUpsert = true }).ToList();
        await Collection.BulkWriteAsync(models, new BulkWriteOptions { IsOrdered = false }, cancellationToken).ConfigureAwait(false);
        return activities.Count;
    }

    /// <inheritdoc />
    public Task SaveDetailAsync(StravaActivityDetailData detail, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(detail);
        return Collection.UpdateOneAsync(
            F.Eq(d => d.ActivityId, detail.ActivityId),
            U.Combine(
                U.Set(d => d.HasDetail, true),
                U.Set(d => d.Calories, detail.Calories),
                U.Set(d => d.DetailCipher, _protector.Protect(detail.DetailJson, DetailContext)),
                U.Set(d => d.BestEfforts, detail.BestEfforts.ToList())),
            cancellationToken: cancellationToken);
    }

    /// <inheritdoc />
    public Task MarkStreamsReadAsync(long activityId, CancellationToken cancellationToken = default) =>
        Collection.UpdateOneAsync(F.Eq(d => d.ActivityId, activityId), U.Set(d => d.HasStreams, true), cancellationToken: cancellationToken);

    /// <inheritdoc />
    public async Task<DateTimeOffset?> GetLatestStartAsync(CancellationToken cancellationToken = default)
    {
        StravaActivityDocument? latest = await Collection.Find(F.Empty).SortByDescending(d => d.Start).Limit(1)
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return latest?.Start;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<long>> GetIdsStartedFromAsync(DateTimeOffset from, CancellationToken cancellationToken = default) =>
        await Collection.Find(F.Gte(d => d.Start, from)).Project(d => d.ActivityId).ToListAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public async Task<IReadOnlyList<(long Id, bool NeedsDetail, bool NeedsStreams, bool Manual)>> GetPendingAsync(int limit, CancellationToken cancellationToken = default)
    {
        List<StravaActivityDocument> documents = await Collection
            .Find(F.Or(F.Eq(d => d.HasDetail, false), F.Eq(d => d.HasStreams, false)))
            .SortByDescending(d => d.Start).Limit(limit)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return documents.Select(d => (d.ActivityId, !d.HasDetail, !d.HasStreams, d.Manual)).ToList();
    }

    /// <inheritdoc />
    public async Task<int> DeleteAsync(IReadOnlyCollection<long> activityIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(activityIds);
        if (activityIds.Count == 0)
        {
            return 0;
        }

        DeleteResult result = await Collection.DeleteManyAsync(F.In(d => d.ActivityId, activityIds), cancellationToken).ConfigureAwait(false);
        return (int)result.DeletedCount;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<TrainingActivity>> GetFromDayAsync(string fromDay, CancellationToken cancellationToken = default)
    {
        List<StravaActivityDocument> documents = await Collection.Find(F.Gte(d => d.Day, fromDay))
            .SortByDescending(d => d.Start).ToListAsync(cancellationToken).ConfigureAwait(false);
        return documents.Select(ToActivity).ToList();
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<TrainingActivity>> GetLatestAsync(int count, CancellationToken cancellationToken = default)
    {
        List<StravaActivityDocument> documents = await Collection.Find(F.Empty)
            .SortByDescending(d => d.Start).Limit(count).ToListAsync(cancellationToken).ConfigureAwait(false);
        return documents.Select(ToActivity).ToList();
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<TrainingDaySport>> GetDaySportsAsync(CancellationToken cancellationToken = default)
    {
        var rows = await Collection.Find(F.Empty)
            .Project(d => new { d.Day, d.SportType, d.MovingSeconds })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Select(r => new TrainingDaySport(r.Day, r.SportType, r.MovingSeconds)).ToList();
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<TrainingRecord>> GetRunBestEffortsAsync(CancellationToken cancellationToken = default)
    {
        List<StravaActivityDocument> documents = await Collection
            .Find(F.And(F.In(d => d.SportType, new[] { "Run", "TrailRun", "VirtualRun" }), F.Ne(d => d.BestEfforts, null)))
            .Project<StravaActivityDocument>(Builders<StravaActivityDocument>.Projection.Include(d => d.Day).Include(d => d.BestEfforts).Include(d => d.SportType))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return documents
            .SelectMany(d => (d.BestEfforts ?? []).Select(e => new TrainingRecord(e.Name, e.DistanceMeters, e.ElapsedSeconds, d.Day)))
            .ToList();
    }

    /// <inheritdoc />
    public async Task<int> CountAsync(CancellationToken cancellationToken = default) =>
        (int)await Collection.CountDocumentsAsync(F.Empty, cancellationToken: cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public async Task<StravaStoredActivity?> GetAsync(long activityId, CancellationToken cancellationToken = default)
    {
        StravaActivityDocument? document = await Collection.Find(F.Eq(d => d.ActivityId, activityId))
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return document is null
            ? null
            : new StravaStoredActivity(
                ToActivity(document),
                _protector.Unprotect(document.SummaryCipher, SummaryContext),
                document.DetailCipher is null ? null : _protector.Unprotect(document.DetailCipher, DetailContext));
    }

    private TrainingActivity ToActivity(StravaActivityDocument d) =>
        new(d.ActivityId, d.Day, d.Start, d.SportType, d.NameCipher is null ? null : _protector.Unprotect(d.NameCipher, NameContext))
        {
            DistanceMeters = d.DistanceMeters,
            MovingSeconds = d.MovingSeconds,
            ElapsedSeconds = d.ElapsedSeconds,
            ElevationGainMeters = d.ElevationGainMeters,
            AverageSpeed = d.AverageSpeed,
            AverageHeartRate = d.AverageHeartRate,
            MaxHeartRate = d.MaxHeartRate,
            AverageWatts = d.AverageWatts,
            Calories = d.Calories,
            RelativeEffort = d.RelativeEffort,
            PrCount = d.PrCount,
        };
}

/// <inheritdoc cref="IStravaStreamsRepository" />
public sealed class StravaStreamsRepository : RepositoryBase<StravaStreamsDocument>, IStravaStreamsRepository
{
    /// <summary>Encryption context of the streams.</summary>
    public const string StreamsContext = "strava_streams.streams";

    private readonly IFieldProtector _protector;

    /// <summary>Creates the repository.</summary>
    public StravaStreamsRepository(AllstatsDatabase database, IFieldProtector protector)
        : base(database, CollectionNames.StravaStreams)
    {
        _protector = protector;
    }

    /// <inheritdoc />
    public Task UpsertAsync(StravaStreamsData streams, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(streams);
        var document = new StravaStreamsDocument
        {
            ActivityId = streams.ActivityId,
            Types = streams.Types.ToList(),
            Count = streams.Count,
            StreamsCipher = _protector.Protect(streams.StreamsJson, StreamsContext),
        };
        return UpsertManyAsync([document], d => Builders<StravaStreamsDocument>.Filter.Eq(x => x.ActivityId, d.ActivityId), cancellationToken);
    }

    /// <inheritdoc />
    public async Task<StravaStreamsData?> GetAsync(long activityId, CancellationToken cancellationToken = default)
    {
        StravaStreamsDocument? document = await Collection.Find(Builders<StravaStreamsDocument>.Filter.Eq(d => d.ActivityId, activityId))
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return document is null
            ? null
            : new StravaStreamsData(document.ActivityId, document.Types, document.Count, _protector.Unprotect(document.StreamsCipher, StreamsContext));
    }

    /// <inheritdoc />
    public Task DeleteAsync(IReadOnlyCollection<long> activityIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(activityIds);
        return activityIds.Count == 0
            ? Task.CompletedTask
            : Collection.DeleteManyAsync(Builders<StravaStreamsDocument>.Filter.In(d => d.ActivityId, activityIds), cancellationToken);
    }
}

/// <inheritdoc cref="IStravaAthleteRepository" />
public sealed class StravaAthleteRepository : RepositoryBase<StravaAthleteDocument>, IStravaAthleteRepository
{
    /// <summary>Encryption context of the profile.</summary>
    public const string AthleteContext = "strava_athlete.athlete";

    /// <summary>Encryption context of the totals.</summary>
    public const string StatsContext = "strava_athlete.stats";

    /// <summary>Encryption context of the zones.</summary>
    public const string ZonesContext = "strava_athlete.zones";

    private readonly IFieldProtector _protector;

    /// <summary>Creates the repository.</summary>
    public StravaAthleteRepository(AllstatsDatabase database, IFieldProtector protector)
        : base(database, CollectionNames.StravaAthlete)
    {
        _protector = protector;
    }

    /// <inheritdoc />
    public Task SaveAsync(StravaAthleteData athlete, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(athlete);
        var document = new StravaAthleteDocument
        {
            UpdatedAt = athlete.UpdatedAt,
            AthleteCipher = _protector.Protect(athlete.AthleteJson, AthleteContext),
            StatsCipher = athlete.StatsJson is null ? null : _protector.Protect(athlete.StatsJson, StatsContext),
            ZonesCipher = athlete.ZonesJson is null ? null : _protector.Protect(athlete.ZonesJson, ZonesContext),
        };
        return UpsertManyAsync([document], d => Builders<StravaAthleteDocument>.Filter.Eq(x => x.Key, d.Key), cancellationToken);
    }

    /// <inheritdoc />
    public async Task<StravaAthleteData?> GetAsync(CancellationToken cancellationToken = default)
    {
        StravaAthleteDocument? document = await Collection.Find(Builders<StravaAthleteDocument>.Filter.Eq(d => d.Key, StravaAthleteDocument.SingleKey))
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return document is null
            ? null
            : new StravaAthleteData(
                document.UpdatedAt,
                _protector.Unprotect(document.AthleteCipher, AthleteContext),
                document.StatsCipher is null ? null : _protector.Unprotect(document.StatsCipher, StatsContext),
                document.ZonesCipher is null ? null : _protector.Unprotect(document.ZonesCipher, ZonesContext));
    }
}
