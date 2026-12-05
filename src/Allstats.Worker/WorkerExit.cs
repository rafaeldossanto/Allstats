namespace Allstats.Worker;

/// <summary>The exit code the worker process returns: 1 after a refused startup, 0 otherwise.</summary>
public sealed class WorkerExit
{
    /// <summary>The exit code.</summary>
    public int Code { get; set; }
}
