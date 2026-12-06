using Allstats.Core.Config;

namespace Allstats.Tests.Config;

public class ZoomStepsTests
{
    [Theory]
    [InlineData(1.0, 1.1)]
    [InlineData(1.1, 1.25)]
    [InlineData(0.5, 0.67)]
    [InlineData(2.0, 2.0)]
    public void In_goes_to_the_next_larger_level_and_stops_at_the_largest(double from, double expected) =>
        Assert.Equal(expected, ZoomSteps.In(from));

    [Theory]
    [InlineData(1.0, 0.9)]
    [InlineData(0.67, 0.5)]
    [InlineData(0.5, 0.5)]
    [InlineData(2.0, 1.75)]
    public void Out_goes_to_the_next_smaller_level_and_stops_at_the_smallest(double from, double expected) =>
        Assert.Equal(expected, ZoomSteps.Out(from));

    [Theory]
    [InlineData(1.04, 1.0)]
    [InlineData(1.2, 1.25)]
    [InlineData(9.0, 2.0)]
    [InlineData(-3.0, 0.5)]
    [InlineData(double.NaN, 1.0)]
    [InlineData(double.PositiveInfinity, 1.0)]
    public void A_stored_value_snaps_to_the_nearest_level(double stored, double expected)
    {
        Assert.Equal(expected, ZoomSteps.Nearest(stored));
        Assert.Equal(expected, new AllstatsSettings { Zoom = stored }.EffectiveZoom);
    }

    [Fact]
    public void Settings_start_at_the_normal_size() => Assert.Equal(1.0, new AllstatsSettings().EffectiveZoom);

    [Theory]
    [InlineData(1.0, "100%")]
    [InlineData(0.67, "67%")]
    [InlineData(1.25, "125%")]
    public void The_level_reads_as_a_percentage(double zoom, string expected) => Assert.Equal(expected, ZoomSteps.Percent(zoom));
}
