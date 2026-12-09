using Allstats.Core.Collection;
using Allstats.Core.Config;
using Allstats.Sources.Health.Auth;
using Allstats.Sources.Health.Strava;

namespace Allstats.Worker;

/// <summary>
/// Handles the sign-outs the app asks for in remote collection mode (<see cref="ISignOutRequestStore"/>). The worker holds
/// the refresh tokens in use, so it is the one that forgets them. For each request it takes the source's collector lease
/// (no collection runs meanwhile, so none writes a token back), revokes the access at the provider, deletes the secret in
/// AWS Secrets Manager, checks it is gone and records the outcome. While a collection holds the lease the request waits for
/// the next round. Logs carry the source and the outcome only.
/// </summary>
internal sealed partial class SignOutProcessor
{
    /// <summary>How long the lease taken for a sign-out lasts.</summary>
    public static readonly TimeSpan LeaseDuration = TimeSpan.FromMinutes(5);

    private const int BatchSize = 10;

    private readonly ISignOutRequestStore _requests;
    private readonly ICollectorLeaseStore _leases;
    private readonly IHealthAccount _google;
    private readonly IStravaAccount _strava;
    private readonly TimeProvider _time;
    private readonly ILogger<SignOutProcessor> _logger;

    public SignOutProcessor(
        ISignOutRequestStore requests,
        ICollectorLeaseStore leases,
        IHealthAccount google,
        IStravaAccount strava,
        TimeProvider time,
        ILogger<SignOutProcessor> logger)
    {
        _requests = requests;
        _leases = leases;
        _google = google;
        _strava = strava;
        _time = time;
        _logger = logger;
    }

    /// <summary>The lease holder of the sign-outs: not the scheduler's, so a running collection keeps the source.</summary>
    public string Holder { get; } = $"{WorkerApp.HolderRole}-sign-out:{Guid.NewGuid():N}";

    /// <summary>Handles the pending requests, oldest first.</summary>
    public async Task ProcessAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<SignOutRequest> pending = await _requests.PendingAsync(BatchSize, cancellationToken).ConfigureAwait(false);
        foreach (SignOutRequest request in pending)
        {
            await HandleAsync(request, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task HandleAsync(SignOutRequest request, CancellationToken cancellationToken)
    {
        (Func<bool> IsSignedIn, Func<CancellationToken, Task<bool>> SignOut)? account = request.Source switch
        {
            SourceIds.Health => (() => _google.IsSignedIn, _google.SignOutAsync),
            SourceIds.Strava => (() => _strava.IsSignedIn, _strava.SignOutAsync),
            _ => null,
        };
        if (account is null)
        {
            await CompleteAsync(request, "?", SignOutOutcome.Failed, cancellationToken).ConfigureAwait(false);
            return;
        }

        DateTimeOffset now = _time.GetUtcNow();
        if (!await _leases.TryAcquireAsync(request.Source, Holder, now, now + LeaseDuration, cancellationToken).ConfigureAwait(false))
        {
            LogWaiting(_logger, request.Source);
            return;
        }

        SignOutOutcome outcome;
        try
        {
            outcome = await SignOutAsync(account.Value.IsSignedIn, account.Value.SignOut, request.Source, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await _leases.ReleaseAsync(request.Source, Holder, CancellationToken.None).ConfigureAwait(false);
        }

        await CompleteAsync(request, request.Source, outcome, cancellationToken).ConfigureAwait(false);
    }

    // The outcome is read back from the vault: only a login that is gone counts as signed out.
    private async Task<SignOutOutcome> SignOutAsync(Func<bool> isSignedIn, Func<CancellationToken, Task<bool>> signOut, string source, CancellationToken cancellationToken)
    {
        try
        {
            if (!isSignedIn())
            {
                return SignOutOutcome.NothingStored;
            }

            bool revoked = await signOut(cancellationToken).ConfigureAwait(false);
            return isSignedIn() ? SignOutOutcome.Failed : revoked ? SignOutOutcome.Revoked : SignOutOutcome.Deleted;
        }
        catch (AllstatsConfigurationException ex)
        {
            // The vault's messages name only the key, never a value.
            LogFailed(_logger, source, ex.Message);
            return SignOutOutcome.Failed;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Any other message may hold data, so only the type is logged.
            LogFailed(_logger, source, ex.GetType().Name);
            return SignOutOutcome.Failed;
        }
    }

    private async Task CompleteAsync(SignOutRequest request, string source, SignOutOutcome outcome, CancellationToken cancellationToken)
    {
        await _requests.CompleteAsync(request.Id, outcome, _time.GetUtcNow(), cancellationToken).ConfigureAwait(false);
        LogDone(_logger, source, outcome);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Sign-out of {Source}: {Outcome}.")]
    private static partial void LogDone(ILogger logger, string source, SignOutOutcome outcome);

    [LoggerMessage(Level = LogLevel.Information, Message = "Sign-out of {Source} waits for the collection that holds the source.")]
    private static partial void LogWaiting(ILogger logger, string source);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Sign-out of {Source} failed: {Reason}")]
    private static partial void LogFailed(ILogger logger, string source, string reason);
}
