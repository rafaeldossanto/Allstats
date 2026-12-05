using Allstats.Core.Collection;
using Allstats.Core.Config;
using Allstats.Core.Security;

namespace Allstats.Tests.Support;

/// <summary>A fake environment: only what a test sets exists.</summary>
internal sealed class FakeEnvironment : IEnvironmentVariables
{
    private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);

    public FakeEnvironment Set(string name, string value)
    {
        _values[name] = value;
        return this;
    }

    public string? Get(string name) => _values.GetValueOrDefault(name);
}

/// <summary>A settings store that never touches the disk.</summary>
internal sealed class FakeSettingsStore : ISettingsStore
{
    public FakeSettingsStore(AllstatsSettings? settings = null) => Current = settings ?? new AllstatsSettings();

    public AllstatsSettings Current { get; private set; }

    public event EventHandler<AllstatsSettings>? Changed;

    public Task SaveAsync(AllstatsSettings settings, CancellationToken cancellationToken = default)
    {
        Current = settings;
        Changed?.Invoke(this, settings);
        return Task.CompletedTask;
    }

    public void Reload() => Changed?.Invoke(this, Current);
}

/// <summary>An in-memory <see cref="ISyncRunStore"/>.</summary>
internal sealed class FakeSyncRunStore : ISyncRunStore
{
    private readonly object _gate = new();
    private readonly List<SyncRun> _runs = [];

    public Dictionary<string, DateTimeOffset> LastSuccess { get; } = new(StringComparer.Ordinal);

    public IReadOnlyList<SyncRun> Runs
    {
        get
        {
            lock (_gate)
            {
                return _runs.ToList();
            }
        }
    }

    public Task RecordAsync(SyncRun run, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            _runs.Add(run);
        }

        return Task.CompletedTask;
    }

    public Task<DateTimeOffset?> GetLastSuccessAsync(string source, CancellationToken cancellationToken = default) =>
        Task.FromResult<DateTimeOffset?>(LastSuccess.TryGetValue(source, out DateTimeOffset value) ? value : null);

    public Task<IReadOnlyList<SyncRun>> GetRecentAsync(string source, int count, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<SyncRun>>(Runs.Where(r => r.Source == source).Reverse().Take(count).ToList());
}

/// <summary>An in-memory <see cref="IDataKeyMarkStore"/>.</summary>
internal sealed class FakeMarkStore : IDataKeyMarkStore
{
    public string? Fingerprint { get; set; }

    public Task<string?> GetFingerprintAsync(CancellationToken cancellationToken = default) => Task.FromResult(Fingerprint);

    public Task<string> SetFingerprintIfAbsentAsync(string fingerprint, CancellationToken cancellationToken = default)
    {
        Fingerprint ??= fingerprint;
        return Task.FromResult(Fingerprint);
    }
}
