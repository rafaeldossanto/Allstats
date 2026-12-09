using System.Buffers;
using System.Text.Json;

namespace Allstats.Mcp.Hosting;

/// <summary>What the access log writes about a JSON-RPC request: its method and, for a tool or prompt, the name.</summary>
/// <param name="Method">The JSON-RPC <c>method</c>, or <c>?</c> when it is not identifier-like.</param>
/// <param name="Tool">For <c>tools/call</c> and <c>prompts/get</c>, <c>params.name</c>; otherwise <c>null</c>.</param>
public sealed record JsonRpcSummary(string? Method, string? Tool);

/// <summary>
/// Reads the JSON-RPC <c>method</c> and, for <c>tools/call</c> and <c>prompts/get</c>, <c>params.name</c>, for
/// <see cref="AccessLogMiddleware"/>. It runs after the token check, so the body of a caller without the token is never
/// parsed. It reads at most <see cref="MaxPeekBytes"/>: a larger body is logged without them. The body stays readable from
/// the start for the MCP endpoint.
/// </summary>
public sealed class JsonRpcPeekMiddleware
{
    /// <summary>The largest body whose method and tool name are read.</summary>
    public const int MaxPeekBytes = 64 * 1024;

    private static readonly object ItemKey = new();
    private readonly RequestDelegate _next;

    /// <summary>Creates the middleware.</summary>
    public JsonRpcPeekMiddleware(RequestDelegate next) => _next = next;

    /// <summary>What was read from the request, or <c>null</c>.</summary>
    public static JsonRpcSummary? Summary(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Items.TryGetValue(ItemKey, out object? value) ? value as JsonRpcSummary : null;
    }

    /// <summary>Reads the summary, then runs the rest of the pipeline.</summary>
    public async Task InvokeAsync(HttpContext context)
    {
        HttpRequest request = context.Request;
        if (HttpMethods.IsPost(request.Method)
            && request.ContentLength is null or <= MaxPeekBytes
            && request.ContentType?.Contains("json", StringComparison.OrdinalIgnoreCase) == true)
        {
            context.Items[ItemKey] = await PeekAsync(request, context.RequestAborted).ConfigureAwait(false);
        }

        await _next(context).ConfigureAwait(false);
    }

    private static async Task<JsonRpcSummary?> PeekAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        // The body is kept in memory (Kestrel caps it at McpApp.MaxRequestBodyBytes), so the endpoint reads it again from
        // the start. Only MaxPeekBytes + 1 bytes are read here: one more than the limit tells a body that is too large.
        request.EnableBuffering((int)McpApp.MaxRequestBodyBytes);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(MaxPeekBytes + 1);
        try
        {
            int length = 0;
            while (length <= MaxPeekBytes)
            {
                int read = await request.Body.ReadAsync(buffer.AsMemory(length, MaxPeekBytes + 1 - length), cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                length += read;
            }

            return length > MaxPeekBytes ? null : Parse(buffer.AsMemory(0, length));
        }
        finally
        {
            request.Body.Position = 0;
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static JsonRpcSummary? Parse(ReadOnlyMemory<byte> body)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(body);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("method", out JsonElement method) || method.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            string? name = method.GetString();
            string? tool = null;
            if (name is "tools/call" or "prompts/get"
                && root.TryGetProperty("params", out JsonElement parameters) && parameters.ValueKind == JsonValueKind.Object
                && parameters.TryGetProperty("name", out JsonElement toolName) && toolName.ValueKind == JsonValueKind.String)
            {
                tool = Safe(toolName.GetString());
            }

            return new JsonRpcSummary(Safe(name), tool);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Keeps only short identifier-like text, so a crafted name cannot inject anything into the log.</summary>
    private static string? Safe(string? text) =>
        text is { Length: > 0 and <= 64 } && text.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '/' or '-' or '.') ? text : "?";
}
