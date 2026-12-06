using Allstats.Core.Overview;

namespace Allstats.Tests.Overview;

public class AiProviderOrderTests
{
    private static AiProviderOverview Provider(string id, long today = 0, long? fiveHourTokens = null) =>
        new(id, today, [], null, null, null, null, fiveHourTokens, null, null, null, null, null, null, null, null);

    private static string[] Order(IEnumerable<AiProviderOverview> providers, Dictionary<string, string> lastUsed) =>
        AiProviderOrder.ByLastUse(providers, lastUsed).Select(p => p.Provider).ToArray();

    [Fact]
    public void The_provider_used_last_comes_first()
    {
        string[] order = Order(
            [Provider("alpha"), Provider("beta"), Provider("gamma")],
            new() { ["alpha"] = "2026-11-02", ["beta"] = "2026-12-05", ["gamma"] = "2026-12-01" });

        Assert.Equal(["beta", "gamma", "alpha"], order);
    }

    [Fact]
    public void On_the_same_day_recent_tokens_then_tokens_today_decide()
    {
        string[] order = Order(
            [Provider("alpha", today: 900, fiveHourTokens: 0), Provider("beta", today: 100, fiveHourTokens: 50), Provider("gamma", today: 500)],
            new() { ["alpha"] = "2026-12-06", ["beta"] = "2026-12-06", ["gamma"] = "2026-12-06" });

        Assert.Equal(["beta", "alpha", "gamma"], order);
    }

    [Fact]
    public void Providers_never_used_go_last_by_name()
    {
        string[] order = Order(
            [Provider("zeta"), Provider("delta"), Provider("alpha")],
            new() { ["zeta"] = "2026-01-10" });

        Assert.Equal(["zeta", "alpha", "delta"], order);
    }
}
