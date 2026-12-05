namespace Allstats.Core.Alerts;

/// <summary>
/// Tells a new alert from one that was already there. An alert is new when its key was not in the previous evaluation;
/// once the condition clears and comes back it is new again.
/// </summary>
public sealed class AlertTracker
{
    private HashSet<string> _known = new(StringComparer.Ordinal);

    /// <summary>Remembers the current alerts and returns the ones that were not there at the previous call.</summary>
    public IReadOnlyList<AppAlert> Update(IReadOnlyList<AppAlert> current)
    {
        var next = new HashSet<string>(current.Select(a => a.Key), StringComparer.Ordinal);
        List<AppAlert> added = current.Where(a => !_known.Contains(a.Key)).ToList();
        _known = next;
        return added;
    }

    /// <summary>Forgets everything, so the next call reports every alert as new (after a change of database, for example).</summary>
    public void Reset() => _known = new HashSet<string>(StringComparer.Ordinal);
}
