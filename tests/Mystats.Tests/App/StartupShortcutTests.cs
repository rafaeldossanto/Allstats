using Mystats.App.Infrastructure;
using Mystats.Core.Config;

namespace Mystats.Tests.App;

/// <summary>The "open with Windows" shortcut, in a temp folder (never the real Startup folder).</summary>
public sealed class StartupShortcutTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "mystats-tests-" + Guid.NewGuid().ToString("N"));

    public StartupShortcutTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Theory]
    [InlineData("Allstats.lnk")]
    [InlineData("Cockpit.lnk")]
    public void A_former_shortcut_is_replaced_by_the_new_one(string former)
    {
        string legacy = Path.Combine(_folder, former);
        File.WriteAllText(legacy, "former shortcut");
        var shortcut = new StartupShortcut(_folder);

        shortcut.ReplaceLegacy();

        Assert.True(shortcut.IsOn);
        Assert.True(File.Exists(Path.Combine(_folder, "Mystats.lnk")));
        Assert.False(File.Exists(legacy));
    }

    [Fact]
    public void Both_former_shortcuts_go_and_one_new_one_stays()
    {
        foreach (LegacyName name in LegacyNames.All)
        {
            File.WriteAllText(Path.Combine(_folder, name.StartupShortcutFileName), "former shortcut");
        }

        var shortcut = new StartupShortcut(_folder);

        shortcut.ReplaceLegacy();

        Assert.True(shortcut.IsOn);
        Assert.Equal(new[] { "Mystats.lnk" }, Directory.EnumerateFiles(_folder).Select(file => Path.GetFileName(file)));
    }

    [Fact]
    public void Without_a_former_shortcut_nothing_is_switched_on()
    {
        var shortcut = new StartupShortcut(_folder);

        shortcut.ReplaceLegacy();

        Assert.False(shortcut.IsOn);
        Assert.Empty(Directory.EnumerateFiles(_folder));
    }
}
