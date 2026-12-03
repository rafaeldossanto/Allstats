using Cockpit.App.Controls;
using Cockpit.App.ViewModels;

namespace Cockpit.Tests.App;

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
