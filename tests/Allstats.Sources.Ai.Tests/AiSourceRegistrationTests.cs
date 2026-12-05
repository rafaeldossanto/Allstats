using Allstats.Core.Collection;
using Allstats.Core.Config;
using Microsoft.Extensions.DependencyInjection;

namespace Allstats.Sources.Ai.Tests;

[CollectionDefinition("process environment", DisableParallelization = true)]
public sealed class ProcessEnvironmentCollection;

/// <summary>
/// The MiniInfos code reads <c>MINIINFOS_DATA_DIR</c> once, so the variable has to be right before any of its types is
/// touched. These tests change process variables, so they never run in parallel with each other, and they restore them.
/// </summary>
[Collection("process environment")]
public sealed class AiSourceRegistrationTests : IDisposable
{
    private static readonly string[] Variables =
    [
        AiDataEnvironment.MiniInfosDataDirVariable,
        AllstatsPaths.DataDirectoryVariable,
        AllstatsPaths.SettingsDirectoryVariable,
        AllstatsPaths.MiniInfosSourceDirectoryVariable,
    ];

    private readonly Dictionary<string, string?> _saved = Variables.ToDictionary(v => v, Environment.GetEnvironmentVariable);
    private readonly string _data = Path.Combine(Path.GetTempPath(), "allstats-ai-env-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        foreach ((string name, string? value) in _saved)
        {
            Environment.SetEnvironmentVariable(name, value);
        }
    }

    [Fact]
    public void Apply_points_miniinfos_at_the_ai_data_dir()
    {
        var paths = new AllstatsPaths("settings", _data);

        AiDataEnvironment.Apply(paths);

        Assert.Equal(Path.Combine(_data, "ai"), Environment.GetEnvironmentVariable("MINIINFOS_DATA_DIR"));
        Assert.Equal(paths.AiDataDir, Environment.GetEnvironmentVariable(AiDataEnvironment.MiniInfosDataDirVariable));
    }

    [Fact]
    public void Registering_the_source_sets_the_variable_before_anything_is_resolved_and_it_follows_allstats_data_dir()
    {
        Environment.SetEnvironmentVariable(AiDataEnvironment.MiniInfosDataDirVariable, null);
        Environment.SetEnvironmentVariable(AllstatsPaths.DataDirectoryVariable, _data);

        new ServiceCollection().AddAllstatsAiSource();

        Assert.Equal(Path.Combine(_data, "ai"), Environment.GetEnvironmentVariable(AiDataEnvironment.MiniInfosDataDirVariable));
    }

    [Fact]
    public void It_overrides_a_variable_left_over_from_elsewhere()
    {
        Environment.SetEnvironmentVariable(AiDataEnvironment.MiniInfosDataDirVariable, Path.Combine(_data, "somewhere-else"));
        Environment.SetEnvironmentVariable(AllstatsPaths.DataDirectoryVariable, _data);

        new ServiceCollection().AddAllstatsAiSource();

        Assert.Equal(Path.Combine(_data, "ai"), Environment.GetEnvironmentVariable(AiDataEnvironment.MiniInfosDataDirVariable));
    }

    [Fact]
    public void The_collector_is_registered_as_an_icollector_once_even_if_the_call_repeats()
    {
        Environment.SetEnvironmentVariable(AllstatsPaths.DataDirectoryVariable, _data);
        var services = new ServiceCollection();

        services.AddAllstatsAiSource();
        services.AddAllstatsAiSource();

        ServiceDescriptor collector = Assert.Single(services, d => d.ServiceType == typeof(ICollector));
        Assert.Equal(typeof(AiCollector), collector.ImplementationType);
        Assert.Equal(ServiceLifetime.Singleton, collector.Lifetime);
    }

    [Fact]
    public void The_source_and_the_importer_use_the_resolved_paths_and_the_source_is_the_miniinfos_adapter()
    {
        Environment.SetEnvironmentVariable(AllstatsPaths.DataDirectoryVariable, _data);
        var services = new ServiceCollection();
        services.AddAllstatsAiSource();
        var paths = new AllstatsPaths("settings", _data);
        var provider = new MapServiceProvider(typeof(AllstatsPaths), paths);

        ServiceDescriptor source = Assert.Single(services, d => d.ServiceType == typeof(IAiUsageSource));
        ServiceDescriptor importer = Assert.Single(services, d => d.ServiceType == typeof(AiDataImporter));

        Assert.IsType<MiniInfosUsageSource>(source.ImplementationFactory!(provider));
        Assert.IsType<AiDataImporter>(importer.ImplementationFactory!(provider));
    }

    [Fact]
    public void Creating_the_adapter_does_not_touch_the_variable()
    {
        Environment.SetEnvironmentVariable(AiDataEnvironment.MiniInfosDataDirVariable, "sentinel");

        _ = new MiniInfosUsageSource(new AllstatsPaths("settings", _data));

        Assert.Equal("sentinel", Environment.GetEnvironmentVariable(AiDataEnvironment.MiniInfosDataDirVariable));
    }

    private sealed class MapServiceProvider(Type type, object instance) : IServiceProvider
    {
        public object? GetService(Type serviceType) => serviceType == type ? instance : null;
    }
}
