using Testcontainers.MongoDb;

[assembly: AssemblyFixture(typeof(Allstats.Worker.Tests.Support.MongoFixture))]

namespace Allstats.Worker.Tests.Support;

/// <summary>One throwaway MongoDB container for the whole test run. Needs Docker; credentials are disposable.</summary>
public sealed class MongoFixture : IAsyncLifetime
{
    private readonly MongoDbContainer _container = new MongoDbBuilder("mongo:8").Build();

    /// <summary>The connection string of the throwaway container.</summary>
    public string ConnectionString => _container.GetConnectionString();

    public async ValueTask InitializeAsync() => await _container.StartAsync();

    public async ValueTask DisposeAsync() => await _container.DisposeAsync();
}
