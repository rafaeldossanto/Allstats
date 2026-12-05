namespace Allstats.Core.Updates;

/// <summary>Where the latest version is announced.</summary>
public interface IUpdateSource
{
    /// <summary>
    /// The latest published release when it is newer than <paramref name="current"/>; <c>null</c> otherwise, and when it
    /// cannot be read (no network, an answer that makes no sense). It never throws for those.
    /// </summary>
    Task<AvailableUpdate?> NewerThanAsync(Version current, CancellationToken cancellationToken);
}
