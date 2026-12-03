using Cockpit.Core;
using Cockpit.Core.Collection;
using Cockpit.Core.Config;
using Cockpit.Core.Overview;
using Cockpit.Core.Security;
using Cockpit.Data;
using Cockpit.Data.Repositories;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Cockpit.Tests;

/// <summary>
/// The tests project has no DI container (only the abstractions are allowed), so the registrations are checked
/// structurally: the contracts are registered and every constructor dependency is registered too.
/// </summary>
public class DependencyInjectionTests
{
    private static ServiceCollection Build()
    {
        var services = new ServiceCollection();
        services.AddCockpitCore();
        services.AddCockpitData();
        return services;
    }

    [Theory]
    [InlineData(typeof(TimeProvider))]
    [InlineData(typeof(IEnvironmentVariables))]
    [InlineData(typeof(CockpitPaths))]
    [InlineData(typeof(ISettingsStore))]
    [InlineData(typeof(ISecretVault))]
    [InlineData(typeof(ISecretStore))]
    [InlineData(typeof(IFieldProtector))]
    [InlineData(typeof(DataKeyManager))]
    [InlineData(typeof(CollectorScheduler))]
    [InlineData(typeof(ISyncRunStore))]
    [InlineData(typeof(IDataKeyMarkStore))]
    [InlineData(typeof(CockpitDatabase))]
    [InlineData(typeof(DatabaseInitializer))]
    [InlineData(typeof(IFinanceAccountRepository))]
    [InlineData(typeof(IFinanceTransactionRepository))]
    [InlineData(typeof(IFinanceBillRepository))]
    [InlineData(typeof(IFinanceInvestmentRepository))]
    [InlineData(typeof(IFinanceDailyRepository))]
    [InlineData(typeof(IAiDailyRepository))]
    [InlineData(typeof(IAiStatusRepository))]
    [InlineData(typeof(ISitesDailyRepository))]
    [InlineData(typeof(ISitesCheckRepository))]
    [InlineData(typeof(IHealthDailyRepository))]
    [InlineData(typeof(IFinanceOverviewQuery))]
    [InlineData(typeof(IAiOverviewQuery))]
    [InlineData(typeof(ISitesOverviewQuery))]
    [InlineData(typeof(IHealthOverviewQuery))]
    [InlineData(typeof(Cockpit.Data.Demo.DemoDataSeeder))]
    public void The_contract_is_registered_exactly_once(Type service)
    {
        Assert.Single(Build(), d => d.ServiceType == service);
    }

    [Fact]
    public void Every_constructor_dependency_is_registered()
    {
        ServiceCollection services = Build();
        var missing = new List<string>();

        foreach (ServiceDescriptor descriptor in services.Where(d => d.ImplementationType is not null))
        {
            System.Reflection.ConstructorInfo ctor = descriptor.ImplementationType!.GetConstructors()
                .OrderByDescending(c => c.GetParameters().Length).First();
            foreach (System.Reflection.ParameterInfo parameter in ctor.GetParameters())
            {
                Type type = parameter.ParameterType;
                bool provided = parameter.HasDefaultValue
                    || (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IEnumerable<>))
                    || (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ILogger<>))
                    || services.Any(d => d.ServiceType == type);
                if (!provided)
                {
                    missing.Add($"{descriptor.ImplementationType.Name} needs {type.Name}");
                }
            }
        }

        Assert.Empty(missing);
    }

    [Fact]
    public void A_test_can_replace_a_service_by_registering_it_first()
    {
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(new Microsoft.Extensions.Time.Testing.FakeTimeProvider());
        services.AddCockpitCore();

        Assert.Single(services, d => d.ServiceType == typeof(TimeProvider));
        Assert.IsType<Microsoft.Extensions.Time.Testing.FakeTimeProvider>(services.Single(d => d.ServiceType == typeof(TimeProvider)).ImplementationInstance);
    }
}
