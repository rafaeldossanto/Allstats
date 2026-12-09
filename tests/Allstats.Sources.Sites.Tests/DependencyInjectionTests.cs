using Allstats.Core.Collection;
using Allstats.Core.Config;
using Allstats.Data.Repositories;
using Allstats.Sources.Sites.Analytics;
using Allstats.Sources.Sites.Tests.Support;
using Allstats.Sources.Sites.Uptime;
using Microsoft.Extensions.DependencyInjection;

namespace Allstats.Sources.Sites.Tests;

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

        services.AddAllstatsSitesSource();
        services.AddAllstatsSitesSource();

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
        services.AddAllstatsSitesSource();

        using ServiceProvider provider = services.BuildServiceProvider(validateScopes: true);

        Assert.NotNull(provider.GetRequiredService<CloudflareClient>());
        Assert.IsType<HttpSiteProbe>(provider.GetRequiredService<ISiteProbe>());
    }

    [Fact]
    public void The_cloudflare_client_follows_no_redirect()
    {
        ServiceCollection services = Services();
        services.AddAllstatsSitesSource();
        using ServiceProvider provider = services.BuildServiceProvider();

        Assert.False(PrimaryHandler(provider, nameof(CloudflareClient)).AllowAutoRedirect);
    }

    // The handler at the end of the client's pipeline: the one that connects and decides about redirects.
    private static SocketsHttpHandler PrimaryHandler(IServiceProvider provider, string client)
    {
        HttpMessageHandler handler = provider.GetRequiredService<IHttpMessageHandlerFactory>().CreateHandler(client);
        while (handler is DelegatingHandler delegating)
        {
            handler = delegating.InnerHandler!;
        }

        return Assert.IsType<SocketsHttpHandler>(handler);
    }

    [Fact]
    public void The_http_clients_log_nothing_that_could_carry_a_url()
    {
        ServiceCollection services = Services();
        services.AddAllstatsSitesSource();

        // RemoveAllLoggers leaves no logging handler registered for the Cloudflare client.
        Assert.DoesNotContain(services, d => d.ServiceType.Name.Contains("LoggingScopeHttpMessageHandler", StringComparison.Ordinal));
        Assert.Equal(new Uri("https://api.cloudflare.com/client/v4/"), CloudflareClient.BaseAddress);
    }
}
