using Allstats.Core.Config;

namespace Allstats.Worker;

/// <summary>
/// The worker's liveness: a file in the data directory rewritten every <see cref="CollectionWorker.Tick"/>. The container's
/// HEALTHCHECK (<c>--healthcheck</c>) passes while it is younger than <see cref="MaxAge"/>. It is written only after startup
/// succeeded, so a worker that refused to start is never healthy.
/// </summary>
public sealed class Heartbeat
{
    /// <summary>File name inside <see cref="AllstatsPaths.DataDirectory"/>.</summary>
    public const string FileName = "worker.heartbeat";

    /// <summary>Oldest heartbeat that still counts as alive.</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(2);

    private readonly AllstatsPaths _paths;
    private readonly TimeProvider _time;

    /// <summary>Creates the heartbeat.</summary>
    public Heartbeat(AllstatsPaths paths, TimeProvider time)
    {
        _paths = paths;
        _time = time;
    }

    /// <summary>The heartbeat file.</summary>
    public string FilePath => PathIn(_paths);

    /// <summary>Writes the heartbeat (the current UTC time, nothing else).</summary>
    public void Beat()
    {
        Directory.CreateDirectory(_paths.DataDirectory);
        File.WriteAllText(FilePath, _time.GetUtcNow().ToString("O", System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>The health check: 0 when the heartbeat is fresh, 1 otherwise.</summary>
    public static int Check() => IsFresh(AllstatsPaths.Resolve(new ProcessEnvironmentVariables()), DateTime.UtcNow) ? 0 : 1;

    /// <summary>Whether the heartbeat in <paramref name="paths"/> was written less than <see cref="MaxAge"/> before <paramref name="utcNow"/>.</summary>
    public static bool IsFresh(AllstatsPaths paths, DateTime utcNow)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var file = new FileInfo(PathIn(paths));
        return file.Exists && utcNow - file.LastWriteTimeUtc < MaxAge;
    }

    private static string PathIn(AllstatsPaths paths) => Path.Combine(paths.DataDirectory, FileName);
}
