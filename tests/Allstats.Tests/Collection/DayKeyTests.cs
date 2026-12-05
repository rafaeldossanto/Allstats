using Allstats.Core.Collection;
using Microsoft.Extensions.Time.Testing;

namespace Allstats.Tests.Collection;

public class DayKeyTests
{
    [Fact]
    public void The_day_is_the_local_date_not_the_UTC_date()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 3, 10, 2, 30, 0, TimeSpan.Zero));
        time.SetLocalTimeZone(TimeZoneInfo.CreateCustomTimeZone("test", TimeSpan.FromHours(-3), "test", "test"));

        Assert.Equal("2026-03-09", DayKey.Today(time));
        Assert.Equal("2026-03-10", DayKey.Of(new DateTimeOffset(2026, 3, 10, 3, 0, 0, TimeSpan.Zero), time));
    }

    [Fact]
    public void Arithmetic_crosses_month_and_year_boundaries()
    {
        Assert.Equal("2026-02-28", DayKey.AddDays("2026-03-01", -1));
        Assert.Equal("2027-01-01", DayKey.AddDays("2026-12-31", 1));
        Assert.Equal(["2026-02-27", "2026-02-28", "2026-03-01"], DayKey.Range("2026-02-27", "2026-03-01"));
    }
}
