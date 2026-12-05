namespace Allstats.Sources.Ai;

/// <summary>
/// Where the AI collector gets its numbers, already in Allstats's shape. The real implementation is a thin adapter over
/// the MiniInfos code; tests use fakes, because the MiniInfos providers read the owner's real chat logs.
/// </summary>
public interface IAiUsageSource
{
    /// <summary>
    /// Reads every installed provider (including the account limits). A provider that fails is listed in
    /// <see cref="AiUsageSnapshot.FailedProviders"/> and does not stop the others. No provider installed is not an error.
    /// </summary>
    /// <exception cref="Allstats.Core.Collection.CollectorException">The source as a whole cannot be read.</exception>
    Task<AiUsageSnapshot> ReadAsync(AiUsageRequest request, CancellationToken cancellationToken);
}
