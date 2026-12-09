using Allstats.Core.Collection;
using Allstats.Core.Config;
using Allstats.Data.Repositories;
using Allstats.Sources.Finance.Pluggy;
using Allstats.Sources.Finance.Tests.Support;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Allstats.Sources.Finance.Tests;

public sealed class DependencyInjectionTests
{
    private static ServiceCollection Services()
    {
        var services = new ServiceCollection();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<ISecretStore>(FakeSecretStore.WithCredentials());
        services.AddSingleton<IFinanceAccountRepository, FakeAccountRepository>();
        services.AddSingleton<IFinanceTransactionRepository, FakeTransactionRepository>();
        services.AddSingleton<IFinanceBillRepository, FakeBillRepository>();
        services.AddSingleton<IFinanceInvestmentRepository, FakeInvestmentRepository>();
        services.AddSingleton<IFinanceDailyRepository, FakeDailyRepository>();
        services.AddSingleton<ISyncRunStore, FakeSyncRunStore>();
        return services;
    }

    [Fact]
    public void Registers_the_finance_collector_as_an_icollector_exactly_once()
    {
        ServiceCollection services = Services();

        services.AddAllstatsFinanceSource();
        services.AddAllstatsFinanceSource();

        using ServiceProvider provider = services.BuildServiceProvider(validateScopes: true);
        ICollector collector = Assert.Single(provider.GetServices<ICollector>());
        Assert.IsType<FinanceCollector>(collector);
        Assert.Equal(SourceIds.Finance, collector.SourceId);
        Assert.Equal(TimeSpan.FromHours(6), collector.DefaultInterval);
    }

    [Fact]
    public void Every_dependency_of_the_collector_resolves_with_the_fakes_in_place()
    {
        ServiceCollection services = Services();
        services.AddAllstatsFinanceSource();

        using ServiceProvider provider = services.BuildServiceProvider(validateScopes: true);

        Assert.NotNull(provider.GetRequiredService<PluggyClient>());
    }

    [Fact]
    public void The_typed_client_points_at_pluggy_with_a_timeout()
    {
        ServiceCollection services = Services();
        services.AddAllstatsFinanceSource();
        using ServiceProvider provider = services.BuildServiceProvider();

        HttpClient http = provider.GetRequiredService<IHttpClientFactory>().CreateClient(nameof(PluggyClient));

        Assert.Equal(new Uri("https://api.pluggy.ai"), http.BaseAddress);
        Assert.Equal(TimeSpan.FromSeconds(10), http.Timeout);
    }

    [Fact]
    public void The_pluggy_client_follows_no_redirect_which_would_carry_the_api_key_to_another_host()
    {
        ServiceCollection services = Services();
        services.AddAllstatsFinanceSource();
        using ServiceProvider provider = services.BuildServiceProvider();

        Assert.False(PrimaryHandler(provider, nameof(PluggyClient)).AllowAutoRedirect);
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
    public async Task The_http_pipeline_logs_nothing_because_a_request_log_would_carry_the_item_id()
    {
        var logs = new CapturingLoggerProvider();
        ServiceCollection services = Services();
        services.AddLogging(builder => builder.SetMinimumLevel(LogLevel.Trace).AddProvider(logs));
        services.AddAllstatsFinanceSource();
        var handler = new FakePluggyHandler().OnAuth("key-1").OnGet("/items/item-0001", Fixtures.Item());
        services.AddHttpClient(nameof(PluggyClient)).ConfigurePrimaryHttpMessageHandler(() => handler);
        using ServiceProvider provider = services.BuildServiceProvider();

        await provider.GetRequiredService<PluggyClient>().GetItemAsync(Fixtures.ItemId, CancellationToken.None);

        Assert.Single(handler.RequestsTo("/items/item-0001")); // the request did go through the factory pipeline
        Assert.Empty(logs.Entries);
    }

    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        private readonly List<string> _entries = [];

        public IReadOnlyList<string> Entries
        {
            get
            {
                lock (_entries)
                {
                    return _entries.ToList();
                }
            }
        }

        public ILogger CreateLogger(string categoryName) => new Capture(this, categoryName);

        public void Dispose()
        {
        }

        private sealed class Capture(CapturingLoggerProvider owner, string category) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                lock (owner._entries)
                {
                    owner._entries.Add($"{category}: {formatter(state, exception)}");
                }
            }
        }
    }
}
