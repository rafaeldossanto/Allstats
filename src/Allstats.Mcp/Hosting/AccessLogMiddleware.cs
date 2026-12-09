using System.Diagnostics;

namespace Allstats.Mcp.Hosting;

/// <summary>
/// One log line per request: method, path, JSON-RPC method, tool name, status, duration and client address.
/// Nothing from the headers, the arguments or the results is ever logged. It never reads the body: the JSON-RPC method and
/// tool name come from <see cref="JsonRpcPeekMiddleware"/>, which runs only for callers with the token.
/// </summary>
public sealed partial class AccessLogMiddleware
{
    /// <summary>The log category of the access log.</summary>
    public const string Category = "Allstats.Mcp.Access";

    private readonly RequestDelegate _next;
    private readonly ILogger _logger;

    /// <summary>Creates the middleware.</summary>
    public AccessLogMiddleware(RequestDelegate next, ILoggerFactory loggers)
    {
        _next = next;
        _logger = loggers.CreateLogger(Category);
    }

    /// <summary>Logs the request after it ran.</summary>
    public async Task InvokeAsync(HttpContext context)
    {
        long started = Stopwatch.GetTimestamp();
        try
        {
            await _next(context).ConfigureAwait(false);
        }
        finally
        {
            JsonRpcSummary? rpc = JsonRpcPeekMiddleware.Summary(context);
            LogRequest(
                _logger,
                context.Request.Method,
                context.Request.Path.Value ?? "",
                rpc?.Method ?? "-",
                rpc?.Tool ?? "-",
                context.Response.StatusCode,
                (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds,
                McpApp.ClientAddress(context));
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "{HttpMethod} {Path} rpc={RpcMethod} tool={Tool} status={Status} ms={DurationMs} client={Client}")]
    private static partial void LogRequest(ILogger logger, string httpMethod, string path, string rpcMethod, string tool, int status, long durationMs, string client);
}
