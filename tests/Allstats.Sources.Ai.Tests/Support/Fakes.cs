using Allstats.Data.Documents;
using Allstats.Data.Repositories;
using Allstats.Sources.Ai;

namespace Allstats.Sources.Ai.Tests.Support;

/// <summary>A source that returns what a test says and remembers what it was asked.</summary>
internal sealed class FakeAiUsageSource : IAiUsageSource
{
    public List<AiUsageRequest> Requests { get; } = [];

    public Func<AiUsageRequest, AiUsageSnapshot> Answer { get; set; } = _ => AiUsageSnapshot.Empty;

    public Task<AiUsageSnapshot> ReadAsync(AiUsageRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Requests.Add(request);
        return Task.FromResult(Answer(request));
    }
}

internal sealed class FakeAiDailyRepository : IAiDailyRepository
{
    public List<AiDailyDocument> Written { get; } = [];

    public Exception? Failure { get; set; }

    public Task<int> UpsertAsync(IReadOnlyCollection<AiDailyDocument> days, CancellationToken cancellationToken = default)
    {
        if (Failure is not null)
        {
            throw Failure;
        }

        Written.AddRange(days);
        return Task.FromResult(days.Count);
    }

    public Task<IReadOnlyList<AiDailyDocument>> GetRangeAsync(string fromDay, string toDay, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<AiDailyDocument>>(Written.ToList());
}

internal sealed class FakeAiStatusRepository : IAiStatusRepository
{
    public List<AiStatusDocument> Written { get; } = [];

    public Task<int> UpsertAsync(IReadOnlyCollection<AiStatusDocument> statuses, CancellationToken cancellationToken = default)
    {
        Written.AddRange(statuses);
        return Task.FromResult(statuses.Count);
    }

    public Task<IReadOnlyList<AiStatusDocument>> GetAllAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<AiStatusDocument>>(Written.ToList());
}

/// <summary>A temporary folder tree for one test, removed afterwards.</summary>
internal sealed class TempFolders : IDisposable
{
    public TempFolders()
    {
        Root = Path.Combine(Path.GetTempPath(), "allstats-ai-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
    }

    public string Root { get; }

    /// <summary>Where a fictitious MiniInfos installation keeps its files.</summary>
    public string MiniInfos => Path.Combine(Root, "miniinfos");

    public Allstats.Core.Config.AllstatsPaths Paths =>
        new(Path.Combine(Root, "settings"), Path.Combine(Root, "data"), MiniInfos);

    public void Dispose()
    {
        if (Directory.Exists(Root))
        {
            Directory.Delete(Root, recursive: true);
        }
    }
}
