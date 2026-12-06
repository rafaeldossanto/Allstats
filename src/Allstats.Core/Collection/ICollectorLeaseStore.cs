namespace Allstats.Core.Collection;

/// <summary>
/// A lease per source shared by every process that collects (the app on the PC and the server worker), so a source is
/// never collected by two processes at once: provider rate limits are per account, and Strava rotates its refresh token,
/// so two runners would break each other. Implemented by <c>Allstats.Data</c> over <c>collector_leases</c>.
/// </summary>
public interface ICollectorLeaseStore
{
    /// <summary>
    /// Takes or renews the lease of <paramref name="source"/> for <paramref name="holder"/> until
    /// <paramref name="expiresAt"/>. Succeeds when nobody holds it, the previous lease expired at <paramref name="now"/>,
    /// or <paramref name="holder"/> already holds it. Atomic across processes.
    /// </summary>
    /// <returns><c>true</c> when <paramref name="holder"/> holds the lease now.</returns>
    Task<bool> TryAcquireAsync(string source, string holder, DateTimeOffset now, DateTimeOffset expiresAt, CancellationToken cancellationToken = default);

    /// <summary>Gives the lease back when <paramref name="holder"/> holds it; does nothing otherwise.</summary>
    Task ReleaseAsync(string source, string holder, CancellationToken cancellationToken = default);
}
