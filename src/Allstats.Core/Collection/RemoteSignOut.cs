namespace Allstats.Core.Collection;

/// <summary>What became of a sign-out the app asked the server worker to do.</summary>
public enum SignOutOutcome
{
    /// <summary>The worker has not handled it yet.</summary>
    Pending,

    /// <summary>The worker deleted the login and the provider confirmed the revocation.</summary>
    Revoked,

    /// <summary>The worker deleted the login, but the provider did not confirm the revocation.</summary>
    Deleted,

    /// <summary>The worker had no login for the source.</summary>
    NothingStored,

    /// <summary>The worker could not delete the login: it is still stored on the server.</summary>
    Failed,
}

/// <summary>A sign-out the app asked the server worker to do.</summary>
/// <param name="Id">The request id.</param>
/// <param name="Source">The source whose login to forget: <see cref="SourceIds.Health"/> or <see cref="SourceIds.Strava"/>.</param>
/// <param name="RequestedAt">When the app asked.</param>
/// <param name="Outcome">What the worker did, or <see cref="SignOutOutcome.Pending"/>.</param>
/// <param name="CompletedAt">When the worker recorded the outcome.</param>
public sealed record SignOutRequest(string Id, string Source, DateTimeOffset RequestedAt, SignOutOutcome Outcome, DateTimeOffset? CompletedAt);

/// <summary>
/// The sign-outs of remote collection mode. The server worker holds the refresh tokens in use (in AWS Secrets Manager,
/// where Strava's rotates), so only it can forget them: the app records a request, the worker revokes the access at the
/// provider, deletes the secret, checks it is gone and records the outcome, and the app reads it back. Implemented by
/// <c>Allstats.Data</c> over <c>sign_out_requests</c>.
/// </summary>
public interface ISignOutRequestStore
{
    /// <summary>Records a request to sign out of <paramref name="source"/>; returns its id.</summary>
    Task<string> RequestAsync(string source, DateTimeOffset at, CancellationToken cancellationToken = default);

    /// <summary>The request, or <c>null</c> when there is none with this id.</summary>
    Task<SignOutRequest?> GetAsync(string id, CancellationToken cancellationToken = default);

    /// <summary>The pending requests, oldest first, at most <paramref name="limit"/>.</summary>
    Task<IReadOnlyList<SignOutRequest>> PendingAsync(int limit, CancellationToken cancellationToken = default);

    /// <summary>Records the outcome of a pending request (a request already handled keeps its outcome).</summary>
    Task CompleteAsync(string id, SignOutOutcome outcome, DateTimeOffset at, CancellationToken cancellationToken = default);
}

/// <summary>Asks the server worker to sign out of a source and waits for its answer (remote collection mode).</summary>
public sealed class RemoteSignOut
{
    /// <summary>How often the answer is read.</summary>
    public static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);

    /// <summary>How long the app waits; the request stays and the worker still handles it later.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromMinutes(2);

    private readonly ISignOutRequestStore _requests;
    private readonly TimeProvider _time;

    /// <summary>Creates the helper.</summary>
    public RemoteSignOut(ISignOutRequestStore requests, TimeProvider time)
    {
        _requests = requests;
        _time = time;
    }

    /// <summary>
    /// Records the request, then reads it every <see cref="PollInterval"/> until the worker answers. Returns the outcome,
    /// or <see cref="SignOutOutcome.Pending"/> when <see cref="Timeout"/> passed first.
    /// </summary>
    public async Task<SignOutOutcome> RunAsync(string source, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(source);
        DateTimeOffset started = _time.GetUtcNow();
        string id = await _requests.RequestAsync(source, started, cancellationToken).ConfigureAwait(false);
        while (true)
        {
            SignOutRequest? request = await _requests.GetAsync(id, cancellationToken).ConfigureAwait(false);
            if (request is { Outcome: not SignOutOutcome.Pending })
            {
                return request.Outcome;
            }

            if (_time.GetUtcNow() - started >= Timeout)
            {
                return SignOutOutcome.Pending;
            }

            await Task.Delay(PollInterval, _time, cancellationToken).ConfigureAwait(false);
        }
    }
}
