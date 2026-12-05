using Allstats.App.Formatting;
using Allstats.Core.Config;
using Allstats.Core.Overview;
using Allstats.Tests.Support;

namespace Allstats.Tests.App;

public class FormattingTests
{
    [Theory]
    [InlineData(1234.56, "R$ 1.234,56")]
    [InlineData(0, "R$ 0,00")]
    [InlineData(-5.5, "-R$ 5,50")]
    [InlineData(1234567.891, "R$ 1.234.567,89")]
    public void Money_uses_pt_BR(double value, string expected) =>
        Assert.Equal(expected, PtBr.Money((decimal)value));

    [Fact]
    public void Money_in_other_currencies()
    {
        Assert.Equal("US$ 20,00", PtBr.Money(20m, "USD"));
        Assert.Equal("5,00 CHF", PtBr.Money(5m, "CHF"));
    }

    [Theory]
    [InlineData(950, "950")]
    [InlineData(1000, "1 mil")]
    [InlineData(1500, "1,5 mil")]
    [InlineData(350_000, "350 mil")]
    [InlineData(999_960, "1 mi")]
    [InlineData(1_200_000, "1,2 mi")]
    [InlineData(3_000_000_000, "3 bi")]
    public void Tokens_are_folded(double value, string expected) =>
        Assert.Equal(expected, PtBr.Tokens((long)value));

    [Fact]
    public void Ago_reads_naturally()
    {
        var now = new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);
        Assert.Equal("agora", PtBr.Ago(now.AddSeconds(-20), now));
        Assert.Equal("há 5 min", PtBr.Ago(now.AddMinutes(-5), now));
        Assert.Equal("há 2 h", PtBr.Ago(now.AddHours(-2), now));
        Assert.Equal("há 3 dias", PtBr.Ago(now.AddDays(-3), now));
    }

    [Fact]
    public void In_and_clock_time()
    {
        var now = new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);
        Assert.Equal("em 40 min", PtBr.In(now.AddMinutes(40), now));
        Assert.Equal("em 2 h 10 min", PtBr.In(now.AddMinutes(130), now));
        Assert.Equal("em 3 dias", PtBr.In(now.AddDays(3), now));
        Assert.Equal("14:30", PtBr.ClockTime(now.AddMinutes(150), now, TimeZoneInfo.Utc));
        Assert.Equal("05/12 12:00", PtBr.ClockTime(now.AddDays(3), now, TimeZoneInfo.Utc));
    }

    [Fact]
    public void Numbers_and_durations()
    {
        Assert.Equal("8.432", PtBr.Integer(8432));
        Assert.Equal("7 h 32 min", PtBr.Hours(452));
        Assert.Equal("8 h", PtBr.Hours(480));
        Assert.Equal("45 min", PtBr.Hours(45));
        Assert.Equal("+12%", PtBr.SignedPercent(12.4));
        Assert.Equal("-5%", PtBr.SignedPercent(-5));
        Assert.Equal("02/12", PtBr.ShortDay("2026-12-02"));
    }

    [Fact]
    public void Health_values_carry_units()
    {
        Assert.Equal("58 bpm", HealthFormat.Value(HealthMetric.RestingHeartRate, 58));
        Assert.Equal("72,4 kg", HealthFormat.Value(HealthMetric.Weight, 72.4));
        Assert.Equal("7 h 32 min", HealthFormat.Value(HealthMetric.SleepMinutes, 452));
    }
}

public class VaultPrefixTests
{
    [Fact]
    public void The_test_prefix_replaces_the_default_only_when_set()
    {
        Assert.Equal("Allstats:", SecretCatalog.ResolveVaultPrefix(new FakeEnvironment()));
        Assert.Equal(
            "Allstats-Smoke-x:",
            SecretCatalog.ResolveVaultPrefix(new FakeEnvironment().Set("ALLSTATS_VAULT_PREFIX", "Allstats-Smoke-x:")));
    }
}
