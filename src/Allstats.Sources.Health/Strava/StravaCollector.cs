using System.Text.Json;
using Allstats.Core.Collection;
using Allstats.Data.Repositories;
using Allstats.Sources.Health.Auth;

namespace Allstats.Sources.Health.Strava;

/// <summary>
/// Reads the Strava account, every hour, read-only:
/// <list type="bullet">
/// <item>The athlete (profile with shoes and bikes), its totals and its zones, into <c>strava_athlete</c>, encrypted.</item>
/// <item>The activity list into <c>strava_activities</c>: the whole history on the first run, then everything that started in the
/// last <see cref="RefreshOverlapDays"/> days before the newest one stored (so edits are picked up). An activity stored in that
/// window that Strava no longer lists was deleted there, and is deleted here too.</item>
/// <item>For each activity, newest first, the detail (splits, laps, best efforts, calories, device) and the second-by-second
/// streams (into <c>strava_streams</c>, encrypted). These are the expensive reads: a run does at most
/// <see cref="MaxActivitiesPerRun"/> activities and stops early when Strava's read budget runs low, so a long history fills in
/// over several runs without hitting the limit.</item>
/// </list>
/// No client or no login means "not configured" before the first success and "sign in again" after it. A 429 or a network
/// failure keeps what was stored so far, then ends the run with that error.
/// </summary>
internal sealed class StravaCollector : ICollector
{
    /// <summary>Days before the newest stored activity that a later run reads again.</summary>
    public const int RefreshOverlapDays = 30;

    /// <summary>The most activities whose detail and streams one run reads.</summary>
    public const int MaxActivitiesPerRun = 30;

    /// <summary>The most list pages one run follows (200 activities each).</summary>
    public const int MaxListPages = 50;

    private readonly StravaClient _client;
    private readonly StravaAccessTokenProvider _tokens;
    private readonly IStravaActivityRepository _activities;
    private readonly IStravaStreamsRepository _streams;
    private readonly IStravaAthleteRepository _athlete;
    private readonly ISyncRunStore _runs;

    /// <summary>Creates the collector.</summary>
    public StravaCollector(
        StravaClient client,
        StravaAccessTokenProvider tokens,
        IStravaActivityRepository activities,
        IStravaStreamsRepository streams,
        IStravaAthleteRepository athlete,
        ISyncRunStore runs)
    {
        _client = client;
        _tokens = tokens;
        _activities = activities;
        _streams = streams;
        _athlete = athlete;
        _runs = runs;
    }

    /// <inheritdoc />
    public string SourceId => SourceIds.Strava;

    /// <inheritdoc />
    public TimeSpan DefaultInterval { get; } = SourceDefaults.Interval(SourceIds.Strava);

    /// <inheritdoc />
    public async Task<int> CollectAsync(CollectionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        DateTimeOffset? lastSuccess = await _runs.GetLastSuccessAsync(SourceId, cancellationToken).ConfigureAwait(false);
        try
        {
            _tokens.ReadClient();
        }
        catch (OAuthException ex)
        {
            throw new CollectorException(CollectorErrorKind.NotConfigured, ex.Message);
        }

        if (!_tokens.HasRefreshToken)
        {
            throw lastSuccess is null
                ? new CollectorException(CollectorErrorKind.NotConfigured, "Entre com a conta do Strava nas Configurações para ler os treinos.")
                : new CollectorException(CollectorErrorKind.Unauthorized, StravaOAuth.SignInAgainMessage);
        }

        int written = 0;

        // The athlete first: it is cheap and holds the gear and totals.
        JsonElement athlete = await _client.GetAthleteAsync(cancellationToken).ConfigureAwait(false);
        JsonElement? stats = StravaMapper.AthleteId(athlete) is { } athleteId
            ? await _client.GetStatsAsync(athleteId, cancellationToken).ConfigureAwait(false)
            : null;
        JsonElement? zones = await _client.GetZonesAsync(cancellationToken).ConfigureAwait(false);
        await _athlete.SaveAsync(
            new StravaAthleteData(context.Time.GetUtcNow(), athlete.GetRawText(), stats?.GetRawText(), zones?.GetRawText()),
            cancellationToken).ConfigureAwait(false);
        written++;

        // The list: all of it on the first run, then the recent window again.
        DateTimeOffset? newest = await _activities.GetLatestStartAsync(cancellationToken).ConfigureAwait(false);
        DateTimeOffset? after = newest?.AddDays(-RefreshOverlapDays);
        var listed = new List<StravaActivityData>();
        bool complete = false;
        for (int page = 1; page <= MaxListPages; page++)
        {
            IReadOnlyList<JsonElement> items = await _client.ListActivitiesAsync(after, page, StravaClient.MaxPageSize, cancellationToken).ConfigureAwait(false);
            listed.AddRange(items.Select(StravaMapper.Summary).OfType<StravaActivityData>());
            if (items.Count < StravaClient.MaxPageSize)
            {
                complete = true;
                break;
            }
        }

        written += await _activities.UpsertSummariesAsync(listed, cancellationToken).ConfigureAwait(false);

        if (complete && after is { } since)
        {
            var seen = listed.Select(a => a.ActivityId).ToHashSet();
            List<long> gone = (await _activities.GetIdsStartedFromAsync(since, cancellationToken).ConfigureAwait(false))
                .Where(id => !seen.Contains(id)).ToList();
            await _activities.DeleteAsync(gone, cancellationToken).ConfigureAwait(false);
            await _streams.DeleteAsync(gone, cancellationToken).ConfigureAwait(false);
        }

        // Detail and streams, newest first, within the read budget.
        foreach ((long id, bool needsDetail, bool needsStreams, bool manual) in await _activities.GetPendingAsync(MaxActivitiesPerRun, cancellationToken).ConfigureAwait(false))
        {
            if (_client.Budget is { NearLimit: true })
            {
                break;
            }

            if (needsDetail)
            {
                JsonElement? detail = await _client.GetActivityAsync(id, cancellationToken).ConfigureAwait(false);
                await _activities.SaveDetailAsync(StravaMapper.Detail(id, detail ?? default), cancellationToken).ConfigureAwait(false);
                written++;
            }

            if (needsStreams)
            {
                if (!manual)
                {
                    JsonElement? streams = await _client.GetStreamsAsync(id, cancellationToken).ConfigureAwait(false);
                    if (streams is { } found && StravaMapper.Streams(id, found) is { } data)
                    {
                        await _streams.UpsertAsync(data, cancellationToken).ConfigureAwait(false);
                        written++;
                    }
                }

                await _activities.MarkStreamsReadAsync(id, cancellationToken).ConfigureAwait(false);
            }
        }

        return written;
    }
}
