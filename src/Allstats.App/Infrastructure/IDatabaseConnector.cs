using Allstats.Core.Config;
using Allstats.Core.Security;
using Allstats.Data;
using Allstats.Data.Demo;
using MongoDB.Driver;

namespace Allstats.App.Infrastructure;

/// <summary>How a connection attempt ended.</summary>
public enum ConnectionOutcome
{
    /// <summary>The database answered and the data key matches.</summary>
    Connected,

    /// <summary>The server did not answer (container off, wrong port, wrong credentials).</summary>
    Unreachable,

    /// <summary>The data key is missing or is not the one that encrypted the database.</summary>
    DataKeyProblem,

    /// <summary>The connection string is missing or malformed.</summary>
    InvalidConnection,
}

/// <summary>Opens the database for the app: initializes it (and seeds it in demonstration mode).</summary>
public interface IDatabaseConnector
{
    /// <summary>Connects. Never throws for the known failures: they come back as an outcome. Messages never carry data.</summary>
    Task<ConnectionOutcome> ConnectAsync(bool demoMode, CancellationToken cancellationToken = default);
}

/// <summary>Helpers to classify database failures without ever reading their messages (which may name hosts).</summary>
public static class DatabaseFailure
{
    /// <summary>Whether the exception means "the database cannot be reached right now".</summary>
    public static bool IsUnreachable(Exception exception) =>
        exception is MongoException or TimeoutException or AllstatsConfigurationException;
}

/// <summary><see cref="IDatabaseConnector"/> over <see cref="DatabaseInitializer"/> and <see cref="DemoDataSeeder"/>.</summary>
public sealed class MongoDatabaseConnector : IDatabaseConnector
{
    private readonly DatabaseInitializer _initializer;
    private readonly DemoDataSeeder _seeder;

    /// <summary>Creates the connector.</summary>
    public MongoDatabaseConnector(DatabaseInitializer initializer, DemoDataSeeder seeder)
    {
        _initializer = initializer;
        _seeder = seeder;
    }

    /// <inheritdoc />
    public async Task<ConnectionOutcome> ConnectAsync(bool demoMode, CancellationToken cancellationToken = default)
    {
        try
        {
            if (demoMode)
            {
                await _seeder.SeedAsync(cancellationToken);
            }
            else
            {
                await _initializer.InitializeAsync(cancellationToken);
            }

            return ConnectionOutcome.Connected;
        }
        catch (DataKeyException)
        {
            return ConnectionOutcome.DataKeyProblem;
        }
        catch (AllstatsConfigurationException)
        {
            return ConnectionOutcome.InvalidConnection;
        }
        catch (Exception ex) when (ex is MongoConfigurationException or FormatException or ArgumentException)
        {
            return ConnectionOutcome.InvalidConnection;
        }
        catch (Exception ex) when (ex is MongoException or TimeoutException)
        {
            return ConnectionOutcome.Unreachable;
        }
    }
}
