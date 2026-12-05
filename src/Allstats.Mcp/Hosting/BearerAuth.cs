using System.Security.Cryptography;
using System.Text;
using Allstats.Core.Config;

namespace Allstats.Mcp.Hosting;

/// <summary>Checks a presented bearer token against the configured SHA-256, in constant time. Never stores the token.</summary>
public sealed class BearerTokenCheck
{
    private const string Scheme = "Bearer ";
    private readonly byte[] _expectedHash;

    /// <summary>Creates the check.</summary>
    public BearerTokenCheck(McpServerConfig config)
    {
        _expectedHash = config.TokenHash;
    }

    /// <summary>Whether the <c>Authorization</c> header carries the right token.</summary>
    public bool IsAuthorized(string? authorizationHeader)
    {
        if (authorizationHeader is null || !authorizationHeader.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string token = authorizationHeader[Scheme.Length..].Trim();
        if (token.Length == 0)
        {
            return false;
        }

        byte[] presented = SHA256.HashData(Encoding.UTF8.GetBytes(token));
        return CryptographicOperations.FixedTimeEquals(presented, _expectedHash);
    }
}

/// <summary>Rejects every request without the right bearer token, except the liveness endpoint.</summary>
public sealed class BearerAuthMiddleware
{
    private readonly RequestDelegate _next;
    private readonly BearerTokenCheck _check;

    /// <summary>Creates the middleware.</summary>
    public BearerAuthMiddleware(RequestDelegate next, BearerTokenCheck check)
    {
        _next = next;
        _check = check;
    }

    /// <summary>Runs the check.</summary>
    public async Task InvokeAsync(HttpContext context)
    {
        if (context.Request.Path.Equals(McpApp.HealthPath, StringComparison.OrdinalIgnoreCase))
        {
            await _next(context).ConfigureAwait(false);
            return;
        }

        if (!_check.IsAuthorized(context.Request.Headers.Authorization.ToString() is { Length: > 0 } header ? header : null))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            context.Response.Headers.WWWAuthenticate = "Bearer";
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync("{}").ConfigureAwait(false);
            return;
        }

        await _next(context).ConfigureAwait(false);
    }
}
