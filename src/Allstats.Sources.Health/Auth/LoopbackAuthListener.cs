using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Web;

namespace Allstats.Sources.Health.Auth;

/// <summary>What the browser brought back to the loopback address.</summary>
/// <param name="Code">The authorization code. Never log it.</param>
/// <param name="Error">The error code the provider sent instead (for example <c>access_denied</c>), if any.</param>
/// <param name="Scope">The scopes granted, when the provider sends them back on the redirect (Strava does).</param>
internal sealed record AuthorizationResponse(string? Code, string? Error, string? Scope = null);

/// <summary>
/// The one-shot HTTP listener of the login: a <see cref="TcpListener"/> on <c>127.0.0.1</c> (an ephemeral port unless one
/// is given) that exists only while <see cref="WaitAsync"/> runs. It takes the first request that carries <c>code</c> or
/// <c>error</c> with the expected <c>state</c>, answers with a small page and closes. A return with another <c>state</c>
/// (or none) gets a 400 and is ignored, so a stray or forged request can neither finish the login nor end it; other
/// requests (a browser asking for the icon, a stray probe) get a 404. A <c>TcpListener</c> is used instead of
/// <c>HttpListener</c> because the latter can need a URL reservation (administrator rights) on Windows.
/// </summary>
internal sealed class LoopbackAuthListener : IDisposable
{
    private const int MaxRequestBytes = 8 * 1024;
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(5);

    private readonly TcpListener _listener;
    private readonly string _provider;

    private LoopbackAuthListener(TcpListener listener, string provider)
    {
        _listener = listener;
        _provider = provider;
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    /// <summary>The port the listener got.</summary>
    public int Port { get; }

    /// <summary>The redirect URI to send to Google: <c>http://127.0.0.1:port/</c>.</summary>
    public Uri RedirectUri => new($"http://127.0.0.1:{Port}/");

    /// <summary>
    /// Starts listening on the loopback interface only. <paramref name="port"/> 0 picks an ephemeral port;
    /// <paramref name="provider"/> names the service in the messages ("Google", "Strava").
    /// </summary>
    public static LoopbackAuthListener Start(int port, string provider = "Google")
    {
        var listener = new TcpListener(IPAddress.Loopback, port);
        try
        {
            listener.Start(backlog: 4);
        }
        catch (SocketException)
        {
            listener.Stop();
            throw new OAuthException(OAuthFailure.Provider, $"Não foi possível abrir a porta local para o login do {provider}.");
        }

        return new LoopbackAuthListener(listener, provider);
    }

    /// <summary>
    /// Waits for the browser to come back, then closes. Throws <see cref="OAuthFailure.Cancelled"/> when
    /// <paramref name="cancellationToken"/> fires (the caller sets the login timeout on it).
    /// </summary>
    public async Task<AuthorizationResponse> WaitAsync(string expectedState, CancellationToken cancellationToken)
    {
        try
        {
            while (true)
            {
                using TcpClient client = await _listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
                AuthorizationResponse? response = await HandleAsync(client, expectedState, cancellationToken).ConfigureAwait(false);
                if (response is not null)
                {
                    return response;
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw new OAuthException(OAuthFailure.Cancelled, $"O login com o {_provider} não foi concluído a tempo.");
        }
        finally
        {
            _listener.Stop();
        }
    }

    /// <inheritdoc />
    public void Dispose() => _listener.Stop();

    private async Task<AuthorizationResponse?> HandleAsync(TcpClient client, string expectedState, CancellationToken cancellationToken)
    {
        string? requestLine;
        try
        {
            using var read = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            read.CancelAfter(ReadTimeout);
            requestLine = await ReadRequestLineAsync(client.GetStream(), read.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException
            || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return null; // a client that never finished its request does not stop the login
        }

        NetworkStream stream = client.GetStream();
        if (!TryParse(requestLine, out string? code, out string? error, out string? state, out string? scope))
        {
            await RespondAsync(stream, 404, "Not Found", NotFoundPage, cancellationToken).ConfigureAwait(false);
            return null;
        }

        if (!string.Equals(state, expectedState, StringComparison.Ordinal))
        {
            // Not this login's return: refused, and the login goes on waiting for its own (or for its timeout).
            await RespondAsync(stream, 400, "Bad Request", Page("Login recusado", "A resposta não pertence a este login. Feche esta aba e volte ao Allstats."), cancellationToken)
                .ConfigureAwait(false);
            return null;
        }

        if (error is not null)
        {
            await RespondAsync(stream, 200, "OK", Page("Login cancelado", "Você pode fechar esta aba e voltar ao Allstats."), cancellationToken).ConfigureAwait(false);
            return new AuthorizationResponse(null, error);
        }

        await RespondAsync(stream, 200, "OK", Page("Pronto", "Login concluído. Você pode fechar esta aba e voltar ao Allstats."), cancellationToken).ConfigureAwait(false);
        return new AuthorizationResponse(code, null, scope);
    }

    private static async Task<string?> ReadRequestLineAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        var buffer = new byte[MaxRequestBytes];
        int total = 0;
        while (total < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(total), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            total += read;
            int end = Array.IndexOf(buffer, (byte)'\n', 0, total);
            if (end >= 0)
            {
                return Encoding.ASCII.GetString(buffer, 0, end).TrimEnd('\r');
            }
        }

        return null;
    }

    /// <summary>Accepts only <c>GET /?...</c> carrying <c>code</c> or <c>error</c>.</summary>
    private static bool TryParse(string? requestLine, out string? code, out string? error, out string? state, out string? scope)
    {
        code = error = state = scope = null;
        string[] parts = requestLine?.Split(' ') ?? [];
        if (parts.Length < 2 || parts[0] != "GET")
        {
            return false;
        }

        string target = parts[1];
        int question = target.IndexOf('?', StringComparison.Ordinal);
        if (question < 0 || target[..question] != "/")
        {
            return false;
        }

        System.Collections.Specialized.NameValueCollection query = HttpUtility.ParseQueryString(target[(question + 1)..]);
        code = query["code"];
        error = query["error"];
        state = query["state"];
        scope = query["scope"];
        return !string.IsNullOrEmpty(code) || !string.IsNullOrEmpty(error);
    }

    private static string Page(string title, string message) =>
        "<!doctype html><html lang=\"pt-BR\"><head><meta charset=\"utf-8\"><title>Allstats</title></head>"
        + $"<body style=\"font-family:Segoe UI,sans-serif;background:#10141c;color:#e8ecf4;padding:48px\"><h2>{title}</h2><p>{message}</p></body></html>";

    private static readonly string NotFoundPage = Page("Não encontrado", "Esta porta só serve o login do Allstats.");

    private static async Task RespondAsync(NetworkStream stream, int status, string reason, string body, CancellationToken cancellationToken)
    {
        byte[] content = Encoding.UTF8.GetBytes(body);
        string head = $"HTTP/1.1 {status} {reason}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {content.Length}\r\n"
            + "Cache-Control: no-store\r\nReferrer-Policy: no-referrer\r\nConnection: close\r\n\r\n";
        try
        {
            await stream.WriteAsync(Encoding.ASCII.GetBytes(head), cancellationToken).ConfigureAwait(false);
            await stream.WriteAsync(content, cancellationToken).ConfigureAwait(false);
            await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
        {
            // The browser went away; the answer is only a courtesy.
        }
    }
}
