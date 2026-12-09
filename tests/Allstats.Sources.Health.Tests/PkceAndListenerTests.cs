using System.Net;
using System.Net.Sockets;
using System.Text;
using Allstats.Sources.Health.Auth;
using Allstats.Sources.Health.Tests.Support;

namespace Allstats.Sources.Health.Tests;

public sealed class PkceTests
{
    [Fact]
    public void The_challenge_matches_the_RFC_7636_example()
    {
        // The test vector of RFC 7636, appendix B.
        Assert.Equal("E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM", Pkce.Challenge("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk"));
    }

    [Fact]
    public void A_verifier_has_43_url_safe_characters_and_is_never_repeated()
    {
        string first = Pkce.NewVerifier();
        string second = Pkce.NewVerifier();

        Assert.Equal(43, first.Length);
        Assert.Matches("^[A-Za-z0-9_-]+$", first);
        Assert.NotEqual(first, second);
        Assert.NotEqual(Pkce.RandomToken(24), Pkce.RandomToken(24));
    }
}

public sealed class LoopbackAuthListenerTests
{
    private static async Task<string> GetAsync(Uri redirect, string pathAndQuery)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, redirect.Port, TestContext.Current.CancellationToken);
        NetworkStream stream = client.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"GET {pathAndQuery} HTTP/1.1\r\nHost: 127.0.0.1\r\n\r\n"), TestContext.Current.CancellationToken);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return await reader.ReadToEndAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public void It_listens_on_the_loopback_interface_only_and_on_an_ephemeral_port()
    {
        using LoopbackAuthListener listener = LoopbackAuthListener.Start(0);

        Assert.InRange(listener.Port, 1024, 65535);
        Assert.Equal($"http://127.0.0.1:{listener.Port}/", listener.RedirectUri.AbsoluteUri);
    }

    [Fact]
    public async Task It_returns_the_code_when_the_state_matches_answers_the_browser_and_closes()
    {
        using LoopbackAuthListener listener = LoopbackAuthListener.Start(0);
        Task<AuthorizationResponse> waiting = listener.WaitAsync("state-1", TestContext.Current.CancellationToken);

        string answer = await GetAsync(listener.RedirectUri, "/?state=state-1&code=" + TestValues.Code);
        AuthorizationResponse response = await waiting;

        Assert.Equal(TestValues.Code, response.Code);
        Assert.Null(response.Error);
        Assert.StartsWith("HTTP/1.1 200", answer, StringComparison.Ordinal);
        Assert.DoesNotContain(TestValues.Code, answer, StringComparison.Ordinal);

        // Closed: nothing accepts connections any more.
        using var late = new TcpClient();
        await Assert.ThrowsAnyAsync<SocketException>(async () => await late.ConnectAsync(IPAddress.Loopback, listener.Port, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("/?state=other&code=forged-code")]
    [InlineData("/?code=forged-code")]
    [InlineData("/?state=other&error=access_denied")]
    public async Task A_return_with_another_state_is_refused_and_the_login_keeps_waiting_for_its_own(string forged)
    {
        using LoopbackAuthListener listener = LoopbackAuthListener.Start(0);
        Task<AuthorizationResponse> waiting = listener.WaitAsync("state-1", TestContext.Current.CancellationToken);

        string answer = await GetAsync(listener.RedirectUri, forged);
        Assert.StartsWith("HTTP/1.1 400", answer, StringComparison.Ordinal);
        Assert.DoesNotContain("forged-code", answer, StringComparison.Ordinal);
        Assert.False(waiting.IsCompleted);

        await GetAsync(listener.RedirectUri, "/?state=state-1&code=" + TestValues.Code);
        AuthorizationResponse response = await waiting;
        Assert.Equal(TestValues.Code, response.Code);
        Assert.Null(response.Error);
    }

    [Fact]
    public async Task A_refused_return_does_not_outlive_the_login_timeout()
    {
        using LoopbackAuthListener listener = LoopbackAuthListener.Start(0);
        using var cancellation = new CancellationTokenSource();
        Task<AuthorizationResponse> waiting = listener.WaitAsync("state-1", cancellation.Token);

        await GetAsync(listener.RedirectUri, "/?state=other&code=forged-code");
        cancellation.Cancel();

        OAuthException failure = await Assert.ThrowsAsync<OAuthException>(() => waiting);
        Assert.Equal(OAuthFailure.Cancelled, failure.Failure);
    }

    [Fact]
    public async Task The_error_of_a_cancelled_consent_is_reported_without_a_code()
    {
        using LoopbackAuthListener listener = LoopbackAuthListener.Start(0);
        Task<AuthorizationResponse> waiting = listener.WaitAsync("state-1", TestContext.Current.CancellationToken);

        await GetAsync(listener.RedirectUri, "/?state=state-1&error=access_denied");
        AuthorizationResponse response = await waiting;

        Assert.Null(response.Code);
        Assert.Equal("access_denied", response.Error);
    }

    [Fact]
    public async Task Requests_that_are_not_the_return_get_a_404_and_the_listener_keeps_waiting()
    {
        using LoopbackAuthListener listener = LoopbackAuthListener.Start(0);
        Task<AuthorizationResponse> waiting = listener.WaitAsync("state-1", TestContext.Current.CancellationToken);

        string icon = await GetAsync(listener.RedirectUri, "/favicon.ico");
        string noQuery = await GetAsync(listener.RedirectUri, "/");
        Assert.StartsWith("HTTP/1.1 404", icon, StringComparison.Ordinal);
        Assert.StartsWith("HTTP/1.1 404", noQuery, StringComparison.Ordinal);
        Assert.False(waiting.IsCompleted);

        await GetAsync(listener.RedirectUri, "/?state=state-1&code=" + TestValues.Code);
        Assert.Equal(TestValues.Code, (await waiting).Code);
    }

    [Fact]
    public async Task Cancelling_ends_the_wait_with_a_cancelled_failure_and_frees_the_port()
    {
        using LoopbackAuthListener listener = LoopbackAuthListener.Start(0);
        using var cancellation = new CancellationTokenSource();
        Task<AuthorizationResponse> waiting = listener.WaitAsync("state-1", cancellation.Token);

        cancellation.Cancel();
        OAuthException failure = await Assert.ThrowsAsync<OAuthException>(() => waiting);

        Assert.Equal(OAuthFailure.Cancelled, failure.Failure);
        using var late = new TcpClient();
        await Assert.ThrowsAnyAsync<SocketException>(async () => await late.ConnectAsync(IPAddress.Loopback, listener.Port, TestContext.Current.CancellationToken));
    }
}
