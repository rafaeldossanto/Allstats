using Cockpit.Core.Collection;
using Cockpit.Core.Config;
using Cockpit.Data.Repositories;
using Cockpit.Sources.Health.Api;
using Cockpit.Sources.Health.Auth;
using Cockpit.Sources.Health.Tests.Support;
using Microsoft.Extensions.DependencyInjection;

namespace Cockpit.Sources.Health.Tests;

public sealed class DependencyInjectionTests
{
    private static ServiceCollection Services()
    {
        var services = new ServiceCollection();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<ISecretStore>(FakeSecretStore.Configured());
        services.AddSingleton<ISettingsStore>(new FakeSettingsStore());
        services.AddSingleton<IHealthDailyRepository, FakeHealthDailyRepository>();
        services.AddSingleton<IHealthRollupRepository, FakeHealthRollupRepository>();
        services.AddSingleton<IHealthIntradayRepository, FakeHealthIntradayRepository>();
        services.AddSingleton<IHealthPointRepository, FakeHealthPointRepository>();
        services.AddSingleton<ISyncRunStore, FakeSyncRunStore>();
        return services;
    }

    [Fact]
    public void Registers_the_collector_as_icollector_exactly_once()
    {
        ServiceCollection services = Services();

        services.AddCockpitHealthSource();
        services.AddCockpitHealthSource();

        using ServiceProvider provider = services.BuildServiceProvider(validateScopes: true);
        ICollector collector = Assert.Single(provider.GetServices<ICollector>());
        Assert.IsType<HealthCollector>(collector);
        Assert.Equal(SourceIds.Health, collector.SourceId);
        Assert.Equal(TimeSpan.FromHours(2), collector.DefaultInterval);
    }

    [Fact]
    public void The_account_and_the_clients_resolve_with_the_fakes_in_place()
    {
        ServiceCollection services = Services();
        services.AddCockpitHealthSource();

        using ServiceProvider provider = services.BuildServiceProvider(validateScopes: true);

        Assert.IsType<GoogleHealthAccount>(provider.GetRequiredService<IHealthAccount>());
        Assert.NotNull(provider.GetRequiredService<GoogleHealthClient>());
        Assert.NotNull(provider.GetRequiredService<IBrowserLauncher>());
    }

    [Fact]
    public void The_http_clients_log_nothing_that_could_carry_a_url()
    {
        ServiceCollection services = Services();
        services.AddCockpitHealthSource();

        Assert.DoesNotContain(services, d => d.ServiceType.Name.Contains("LoggingScopeHttpMessageHandler", StringComparison.Ordinal));
        Assert.Equal(new Uri("https://health.googleapis.com/"), GoogleHealthClient.BaseAddress);
    }

    [Fact]
    public void Only_read_only_scopes_are_requested()
    {
        Assert.Equal(3, GoogleOAuth.Scopes.Count);
        Assert.All(GoogleOAuth.Scopes, s =>
        {
            Assert.StartsWith("https://www.googleapis.com/auth/googlehealth.", s, StringComparison.Ordinal);
            Assert.EndsWith(".readonly", s, StringComparison.Ordinal);
        });
    }
}
