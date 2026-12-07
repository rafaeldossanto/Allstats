using System.Diagnostics;
using System.Text.Json;

namespace Allstats.Mcp.Hosting;

/// <summary>
/// One log line per request: method, path, JSON-RPC method, tool name, status, duration and client address.
/// Nothing from the headers, the arguments or the results is ever logged.
/// </summary>
public sealed partial class AccessLogMiddleware
{
    /// <summary>The log category of the access log.</summary>
    public const string Category = "Allstats.Mcp.Access";

    private const int MaxPeekBytes = 64 * 1024;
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
        (string? rpcMethod, string? tool) = await PeekJsonRpcAsync(context.Request).ConfigureAwait(false);
        try
        {
            await _next(context).ConfigureAwait(false);
        }
        finally
        {
            LogRequest(
                _logger,
                context.Request.Method,
                context.Request.Path.Value ?? "",
                rpcMethod ?? "-",
                tool ?? "-",
                context.Response.StatusCode,
                (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds,
                McpApp.ClientAddress(context));
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "{HttpMethod} {Path} rpc={RpcMethod} tool={Tool} status={Status} ms={DurationMs} client={Client}")]
    private static partial void LogRequest(ILogger logger, string httpMethod, string path, string rpcMethod, string tool, int status, long durationMs, string client);

    /// <summary>
    /// Reads only the JSON-RPC <c>method</c> and, for <c>tools/call</c> and <c>prompts/get</c>, <c>params.name</c> (logged as
    /// <c>tool</c>). The body stays readable.
    /// </summary>
    private static async Task<(string? Method, string? Tool)> PeekJsonRpcAsync(HttpRequest request)
    {
        if (!HttpMethods.IsPost(request.Method) || request.ContentLength is > MaxPeekBytes
            || request.ContentType?.Contains("json", StringComparison.OrdinalIgnoreCase) != true)
        {
            return (null, null);
        }

        request.EnableBuffering(MaxPeekBytes);
        try
        {
            using JsonDocument document = await JsonDocument.ParseAsync(request.Body).ConfigureAwait(false);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("method", out JsonElement method) || method.ValueKind != JsonValueKind.String)
            {
                return (null, null);
            }

            string? name = method.GetString();
            string? tool = null;
            if (name is "tools/call" or "prompts/get"
                && document.RootElement.TryGetProperty("params", out JsonElement parameters) && parameters.ValueKind == JsonValueKind.Object
                && parameters.TryGetProperty("name", out JsonElement toolName) && toolName.ValueKind == JsonValueKind.String)
            {
                tool = Safe(toolName.GetString());
            }

            return (Safe(name), tool);
        }
        catch (JsonException)
        {
            return (null, null);
        }
        finally
        {
            request.Body.Position = 0;
        }
    }

    /// <summary>Keeps only short identifier-like text, so a crafted name cannot inject anything into the log.</summary>
    private static string? Safe(string? text) =>
        text is { Length: > 0 and <= 64 } && text.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '/' or '-' or '.') ? text : "?";
}
