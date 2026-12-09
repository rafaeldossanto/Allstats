using Allstats.Core.Collection;
using Allstats.Core.Config;
using Allstats.Data.Repositories;
using Allstats.Sources.Health.Api;
using Allstats.Sources.Health.Auth;
using Allstats.Sources.Health.Strava;
using Allstats.Sources.Health.Tests.Support;
using Microsoft.Extensions.DependencyInjection;

namespace Allstats.Sources.Health.Tests;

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
        services.AddSingleton<IStravaActivityRepository, FakeStravaActivityRepository>();
        services.AddSingleton<IStravaStreamsRepository, FakeStravaStreamsRepository>();
        services.AddSingleton<IStravaAthleteRepository, FakeStravaAthleteRepository>();
        services.AddSingleton<ISyncRunStore, FakeSyncRunStore>();
        return services;
    }

    [Fact]
    public void Registers_the_google_and_strava_collectors_exactly_once()
    {
        ServiceCollection services = Services();

        services.AddAllstatsHealthSource();
        services.AddAllstatsHealthSource();

        using ServiceProvider provider = services.BuildServiceProvider(validateScopes: true);
        List<ICollector> collectors = provider.GetServices<ICollector>().ToList();
        Assert.Equal(2, collectors.Count);
        ICollector google = Assert.Single(collectors, c => c is HealthCollector);
        Assert.Equal(SourceIds.Health, google.SourceId);
        Assert.Equal(TimeSpan.FromHours(2), google.DefaultInterval);
        ICollector strava = Assert.Single(collectors, c => c is StravaCollector);
        Assert.Equal(SourceIds.Strava, strava.SourceId);
        Assert.Equal(TimeSpan.FromHours(1), strava.DefaultInterval);
    }

    [Fact]
    public void The_account_and_the_clients_resolve_with_the_fakes_in_place()
    {
        ServiceCollection services = Services();
        services.AddAllstatsHealthSource();

        using ServiceProvider provider = services.BuildServiceProvider(validateScopes: true);

        Assert.IsType<GoogleHealthAccount>(provider.GetRequiredService<IHealthAccount>());
        Assert.IsType<StravaAccount>(provider.GetRequiredService<IStravaAccount>());
        Assert.NotNull(provider.GetRequiredService<StravaClient>());
        Assert.NotNull(provider.GetRequiredService<GoogleHealthClient>());
        Assert.NotNull(provider.GetRequiredService<IBrowserLauncher>());
    }

    [Theory]
    [InlineData(nameof(GoogleOAuthClient))]
    [InlineData(nameof(GoogleHealthClient))]
    [InlineData(nameof(StravaOAuthClient))]
    [InlineData(nameof(StravaClient))]
    public void The_http_clients_follow_no_redirect_which_would_resend_a_secret_or_a_token(string client)
    {
        ServiceCollection services = Services();
        services.AddAllstatsHealthSource();
        using ServiceProvider provider = services.BuildServiceProvider();

        Assert.False(PrimaryHandler(provider, client).AllowAutoRedirect);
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
        services.AddAllstatsHealthSource();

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
