using Allstats.Core.Collection;
using Allstats.Core.Config;
using Allstats.Core.Security;
using Allstats.Data;
using MongoDB.Driver;

namespace Allstats.Worker;

/// <summary>
/// Starts the scheduler once the database is ready, then keeps the heartbeat and the settings file fresh. Any problem at
/// startup (configuration, data key, database) stops the process with exit code 1 and one safe log line.
/// </summary>
internal sealed partial class CollectionWorker : BackgroundService
{
    /// <summary>How often the heartbeat is written and the settings file is checked.</summary>
    public static readonly TimeSpan Tick = TimeSpan.FromSeconds(30);

    private readonly IServiceProvider _services;
    private readonly IHostApplicationLifetime _lifetime;
    private readonly WorkerExit _exit;
    private readonly TimeProvider _time;
    private readonly ILogger<CollectionWorker> _logger;

    public CollectionWorker(IServiceProvider services, IHostApplicationLifetime lifetime, WorkerExit exit, TimeProvider time, ILogger<CollectionWorker> logger)
    {
        _services = services;
        _lifetime = lifetime;
        _exit = exit;
        _time = time;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        ReadOnlySettingsStore settings;
        CollectorScheduler scheduler;
        Heartbeat heartbeat;
        try
        {
            settings = _services.GetRequiredService<ReadOnlySettingsStore>();
            if (settings.Current.DemoMode)
            {
                throw new AllstatsConfigurationException("The worker settings have demoMode on: the worker only writes the real database.");
            }

            await _services.GetRequiredService<DatabaseInitializer>().InitializeExistingAsync(stoppingToken).ConfigureAwait(false);
            scheduler = _services.GetRequiredService<CollectorScheduler>();
            heartbeat = _services.GetRequiredService<Heartbeat>();
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex) when (ex is AllstatsConfigurationException or DataKeyException)
        {
            Refuse(ex.Message);
            return;
        }
        catch (Exception ex) when (ex is MongoException or TimeoutException)
        {
            Refuse("The database did not answer.");
            return;
        }

        LogStarted(_logger, scheduler.Holder, string.Join(", ", scheduler.GetStatuses().Select(s => s.SourceId)));
        scheduler.Start();
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                heartbeat.Beat();
                try
                {
                    if (settings.ReloadIfChanged())
                    {
                        LogSettingsReloaded(_logger);
                    }
                }
                catch (AllstatsConfigurationException ex)
                {
                    LogSettingsInvalid(_logger, ex.Message);
                }

                await Task.Delay(Tick, _time, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        finally
        {
            await scheduler.StopAsync().ConfigureAwait(false);
        }
    }

    private void Refuse(string reason)
    {
        LogRefused(_logger, reason);
        _exit.Code = 1;
        _lifetime.StopApplication();
    }

    [LoggerMessage(Level = LogLevel.Critical, Message = "The worker cannot start: {Reason}")]
    private static partial void LogRefused(ILogger logger, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "Worker {Holder} collecting: {Sources}.")]
    private static partial void LogStarted(ILogger logger, string holder, string sources);

    [LoggerMessage(Level = LogLevel.Information, Message = "Settings file changed; new settings applied.")]
    private static partial void LogSettingsReloaded(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Settings file ignored, the previous settings stay: {Reason}")]
    private static partial void LogSettingsInvalid(ILogger logger, string reason);
}
