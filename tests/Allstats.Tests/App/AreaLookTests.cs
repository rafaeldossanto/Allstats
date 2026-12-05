using Allstats.App.Controls;
using Allstats.App.ViewModels;

namespace Allstats.Tests.App;

public class AreaLookTests
{
    [Theory]
    [InlineData(AppPage.Overview, "Overview", "AccentBrush")]
    [InlineData(AppPage.Finance, "Finance", "FinanceBrush")]
    [InlineData(AppPage.Ai, "Ai", "AiBrush")]
    [InlineData(AppPage.Sites, "Sites", "SitesBrush")]
    [InlineData(AppPage.Health, "Health", "HealthBrush")]
    [InlineData(AppPage.Settings, "Settings", "NeutralBrush")]
    public void Every_page_has_its_own_icon_and_accent(AppPage page, string key, string brush)
    {
        Assert.Equal(key, AreaLook.KeyOf(page));
        Assert.Equal(brush, AreaLook.BrushKey(key));
        Assert.Single(AreaLook.Glyph(key));
    }

    [Fact]
    public void Nav_items_and_strip_tiles_take_the_look_of_their_page_and_sleep_has_its_own()
    {
        var status = new AreaStatus(AreaStatusKind.Ok, "ok");

        Assert.Equal("Finance", AreaLook.KeyOf(new NavItem(AppPage.Finance, "Finanças", new object())));
        Assert.Equal("Health", AreaLook.KeyOf(new StripTile("Passos", AppPage.Health, status)));
        Assert.Equal("Sleep", AreaLook.KeyOf(new StripTile("Sono", AppPage.Health, status)));
        Assert.Equal("Neutral", AreaLook.KeyOf(null));
        Assert.Equal(7, new[] { "Overview", "Finance", "Ai", "Sites", "Health", "Sleep", "Settings" }.Select(AreaLook.Glyph).Distinct().Count());
    }
}

public class AreaPaintTests
{
    [Fact]
    public void A_wash_blends_the_accent_over_the_card_as_an_opaque_colour()
    {
        System.Windows.Media.Color card = System.Windows.Media.Color.FromRgb(0x14, 0x1A, 0x23);
        System.Windows.Media.Color accent = System.Windows.Media.Color.FromRgb(0xFF, 0x7B, 0x8A);

        Assert.Equal(card, AreaGradientConverter.Blend(card, accent, 0));
        Assert.Equal(accent, AreaGradientConverter.Blend(card, accent, 255));
        System.Windows.Media.Color half = AreaGradientConverter.Blend(card, accent, 128);
        Assert.Equal(255, half.A);
        Assert.InRange(half.R, 0x88, 0x8B);
    }

    [Theory]
    [InlineData(0.0, 50.0, 4.0)]    // the top
    [InlineData(0.25, 96.0, 50.0)]  // a quarter: the right
    [InlineData(0.5, 50.0, 96.0)]   // half: the bottom
    [InlineData(0.75, 4.0, 50.0)]   // three quarters: the left
    [InlineData(2.0, 50.0, 4.0)]    // above 1 is clamped (a full circle)
    public void The_ring_arc_starts_at_the_top_and_runs_clockwise(double share, double x, double y)
    {
        System.Windows.Point end = ProgressRing.ArcEnd(new System.Windows.Point(50, 50), 46, share);

        Assert.Equal(x, end.X, 6);
        Assert.Equal(y, end.Y, 6);
    }
}
