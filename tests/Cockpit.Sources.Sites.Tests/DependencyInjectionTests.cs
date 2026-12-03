using Cockpit.Core.Collection;
using Cockpit.Core.Config;
using Cockpit.Data.Repositories;
using Cockpit.Sources.Sites.Analytics;
using Cockpit.Sources.Sites.Tests.Support;
using Cockpit.Sources.Sites.Uptime;
using Microsoft.Extensions.DependencyInjection;

namespace Cockpit.Sources.Sites.Tests;

public sealed class DependencyInjectionTests
{
    private static ServiceCollection Services()
    {
        var services = new ServiceCollection();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<ISecretStore>(FakeSecretStore.WithToken());
        services.AddSingleton<ISitesDailyRepository, FakeSitesDailyRepository>();
        services.AddSingleton<ISitesCheckRepository, FakeSitesCheckRepository>();
        return services;
    }

    [Fact]
    public void Registers_both_collectors_as_icollector_exactly_once()
    {
        ServiceCollection services = Services();

        services.AddCockpitSitesSource();
        services.AddCockpitSitesSource();

        using ServiceProvider provider = services.BuildServiceProvider(validateScopes: true);
        ICollector[] collectors = provider.GetServices<ICollector>().ToArray();
        Assert.Equal(2, collectors.Length);
        ICollector uptime = Assert.Single(collectors, c => c.SourceId == SourceIds.SitesUptime);
        ICollector analytics = Assert.Single(collectors, c => c.SourceId == SourceIds.SitesAnalytics);
        Assert.IsType<UptimeCollector>(uptime);
        Assert.IsType<AnalyticsCollector>(analytics);
        Assert.Equal(TimeSpan.FromMinutes(5), uptime.DefaultInterval);
        Assert.Equal(TimeSpan.FromHours(1), analytics.DefaultInterval);
    }

    [Fact]
    public void The_client_and_the_probe_resolve_with_the_fakes_in_place()
    {
        ServiceCollection services = Services();
        services.AddCockpitSitesSource();

        using ServiceProvider provider = services.BuildServiceProvider(validateScopes: true);

        Assert.NotNull(provider.GetRequiredService<CloudflareClient>());
        Assert.IsType<HttpSiteProbe>(provider.GetRequiredService<ISiteProbe>());
    }

    [Fact]
    public void The_http_clients_log_nothing_that_could_carry_a_url()
    {
        ServiceCollection services = Services();
        services.AddCockpitSitesSource();

        // RemoveAllLoggers leaves no logging handler registered for the Cloudflare client.
        Assert.DoesNotContain(services, d => d.ServiceType.Name.Contains("LoggingScopeHttpMessageHandler", StringComparison.Ordinal));
        Assert.Equal(new Uri("https://api.cloudflare.com/client/v4/"), CloudflareClient.BaseAddress);
    }
}
