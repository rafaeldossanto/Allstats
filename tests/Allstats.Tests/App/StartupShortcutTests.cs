using Allstats.App.Infrastructure;
using Allstats.Core.Config;

namespace Allstats.Tests.App;

/// <summary>The "open with Windows" shortcut, in a temp folder (never the real Startup folder).</summary>
public sealed class StartupShortcutTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "allstats-tests-" + Guid.NewGuid().ToString("N"));

    public StartupShortcutTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Fact]
    public void The_former_shortcut_is_replaced_by_the_new_one()
    {
        string legacy = Path.Combine(_folder, LegacyNames.StartupShortcutFileName);
        File.WriteAllText(legacy, "former shortcut");
        var shortcut = new StartupShortcut(_folder);

        shortcut.ReplaceLegacy();

        Assert.True(shortcut.IsOn);
        Assert.True(File.Exists(Path.Combine(_folder, "Allstats.lnk")));
        Assert.False(File.Exists(legacy));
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
