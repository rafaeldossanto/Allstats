using Cockpit.Core;
using Cockpit.Data;

namespace Cockpit.Tests;

public class SkeletonTests
{
    [Fact]
    public void Projects_are_wired_together()
    {
        Assert.Equal("Cockpit.Core", CoreMarker.AssemblyName);
        Assert.Equal("Cockpit.Data", DataMarker.AssemblyName);
        Assert.Equal("Cockpit.App", typeof(Cockpit.App.MainWindow).Assembly.GetName().Name);
    }
}
