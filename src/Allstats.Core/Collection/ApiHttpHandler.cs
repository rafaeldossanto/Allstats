namespace Allstats.Core.Collection;

/// <summary>The primary HTTP handler of the clients that call a provider's API with a key, a token or a client secret.</summary>
public static class ApiHttpHandler
{
    /// <summary>
    /// A handler that never follows a redirect. An API answers where it is called; a redirect followed automatically would
    /// carry a custom key header (Pluggy's <c>X-API-KEY</c>) to another host, and a 307 or 308 would send a form with a
    /// client secret or a refresh token there too. The redirect comes back as a 3xx status instead, which every client
    /// treats as a failure with a safe message. Connections are renewed every 5 minutes, so DNS changes are seen.
    /// </summary>
    public static SocketsHttpHandler Create() => new()
    {
        AllowAutoRedirect = false,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
    };
}
