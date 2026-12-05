using Allstats.Core.Config;
using Allstats.Core.Security;

namespace Allstats.Mcp.Hosting;

/// <summary>
/// Startup checks: the token hash is configured and the data key matches the database, loaded without ever writing.
/// If anything is wrong the server refuses to start, with a message that carries no secret.
/// </summary>
public sealed partial class ReadOnlyStartup : IHostedService
{
    private readonly IServiceProvider _services;
    private readonly DataKeyManager _dataKey;
    private readonly ILogger<ReadOnlyStartup> _logger;

    /// <summary>Creates the startup check.</summary>
    public ReadOnlyStartup(IServiceProvider services, DataKeyManager dataKey, ILogger<ReadOnlyStartup> logger)
    {
        _services = services;
        _dataKey = dataKey;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            _ = _services.GetRequiredService<McpServerConfig>();
            await _dataKey.InitializeReadOnlyAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is AllstatsConfigurationException or DataKeyException)
        {
            LogRefused(_logger, ex.Message);
            throw;
        }

        LogReady(_logger);
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    [LoggerMessage(Level = LogLevel.Critical, Message = "The MCP server refused to start: {Reason}")]
    private static partial void LogRefused(ILogger logger, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "The MCP server is ready (read-only).")]
    private static partial void LogReady(ILogger logger);
}
