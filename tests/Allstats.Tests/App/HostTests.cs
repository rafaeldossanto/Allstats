using Allstats.App;
using Allstats.App.ViewModels;
using Allstats.Core.Collection;
using Microsoft.Extensions.DependencyInjection;

namespace Allstats.Tests.App;

public class HostTests
{
    [Fact]
    public void The_app_graph_resolves_without_creating_any_service()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        AllstatsHost.ConfigureServices(services, new SyncDispatcher());

        // Validates that every constructor dependency of every registration can be satisfied.
        using ServiceProvider provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });

        // Nothing is resolved: that would read the settings folder and the vault of whoever runs the tests.
        Assert.Contains(services, d => d.ServiceType == typeof(ICollector));
        Assert.Contains(services, d => d.ServiceType == typeof(ShellViewModel));
    }
}
