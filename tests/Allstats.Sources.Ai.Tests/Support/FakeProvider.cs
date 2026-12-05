using MiniInfos.Providers;

namespace Allstats.Sources.Ai.Tests.Support;

/// <summary>
/// A fake MiniInfos provider with an in-memory ledger. The real providers read the owner's chat logs from the user
/// profile, so no test creates them.
/// </summary>
internal sealed class FakeProvider : IUsageProvider
{
    public FakeProvider(string id) => Id = id;

    public string Id { get; }

    public bool Installed { get; set; } = true;

    public Exception? Failure { get; set; }

    public List<LedgerEntry> Ledger { get; } = [];

    public PlanWindow ShortWindow { get; set; } = new(TimeSpan.FromHours(5), null);

    public PlanWindow LongWindow { get; set; } = new(TimeSpan.FromDays(7), null);

    public TokenCount ShortTokens { get; set; }

    public TokenCount LongTokens { get; set; }

    public bool? LastIsShown { get; private set; }

    public int Flushes { get; private set; }

    public bool IsInstalled() => Installed;

    public bool IsInUse() => false;

    public Task<UsagePage> ReadAsync(DateTimeOffset now, bool isShown, bool force)
    {
        LastIsShown = isShown;
        if (Failure is not null)
        {
            throw Failure;
        }

        return Task.FromResult(new UsagePage(
            Id,
            new WindowLine(ShortWindow, ShortTokens),
            new WindowLine(LongWindow, LongTokens),
            default,
            default,
            "",
            "",
            "",
            "",
            ""));
    }

    public TokenCount TokensSince(DateTimeOffset start) => TokenCount.Since(Ledger, start);

    public void Flush() => Flushes++;

    public void Add(DateTimeOffset at, long input = 0, long output = 0, long cacheRead = 0, long cacheWrite = 0) =>
        Ledger.Add(new LedgerEntry(at.ToUnixTimeSeconds(), input, output, cacheRead, cacheWrite));
}
