using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Web;
using Allstats.Core.Config;
using Allstats.Sources.Health.Auth;
using Allstats.Sources.Health.Tests.Support;
using Microsoft.Extensions.Time.Testing;

namespace Allstats.Sources.Health.Tests;

/// <summary>A browser that never opens: it records the URL and, when told to, plays the part of the user coming back.</summary>
internal sealed class FakeBrowser : IBrowserLauncher
{
    private readonly TaskCompletionSource _opened = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Uri? Opened { get; private set; }

    /// <summary>Completes when the login asked for the browser (the listener is already open by then).</summary>
    public Task WhenOpened => _opened.Task;

    public Task? Return { get; private set; }

    /// <summary>Builds the path and query the "browser" is redirected to, from the authorization URL's query. <c>null</c>: the user does nothing.</summary>
    public Func<System.Collections.Specialized.NameValueCollection, string?>? Redirect { get; set; }

    public System.Collections.Specialized.NameValueCollection Query => HttpUtility.ParseQueryString(Opened!.Query);

    public void Open(Uri url)
    {
        Opened = url;
        _opened.TrySetResult();
        System.Collections.Specialized.NameValueCollection query = HttpUtility.ParseQueryString(url.Query);
        string? target = Redirect?.Invoke(query);
        if (target is not null)
        {
            Uri redirect = new(query["redirect_uri"]!);
            Return = Task.Run(async () =>
            {
                using var client = new TcpClient();
                await client.ConnectAsync(IPAddress.Loopback, redirect.Port);
                NetworkStream stream = client.GetStream();
                await stream.WriteAsync(Encoding.ASCII.GetBytes($"GET {target} HTTP/1.1\r\nHost: 127.0.0.1\r\n\r\n"));
                using var reader = new StreamReader(stream, Encoding.UTF8);
                await reader.ReadToEndAsync();
            });
        }
    }
}

public sealed class SignInTests
{
    private static (GoogleHealthAccount Account, Rig Rig, FakeBrowser Browser) Create(FakeSecretStore? secrets = null, AllstatsSettings? settings = null)
    {
        var rig = new Rig(secrets ?? FakeSecretStore.Configured(refreshToken: false));
        var browser = new FakeBrowser { Redirect = q => $"/?state={Uri.EscapeDataString(q["state"]!)}&code={TestValues.Code}" };
        var account = new GoogleHealthAccount(new FakeSettingsStore(settings), rig.Tokens, rig.Oauth, browser, rig.Time);
        return (account, rig, browser);
    }

    [Fact]
    public async Task A_login_sends_a_PKCE_S256_request_with_read_only_scopes_and_a_loopback_redirect()
    {
        (GoogleHealthAccount account, Rig rig, FakeBrowser browser) = Create();
        rig.Handler.Respond = r => FakeGoogleHandler.Token(TestValues.NewRefreshToken);

        HealthSignInResult result = await account.SignInAsync(TestContext.Current.CancellationToken);
        await browser.Return!;

        Assert.True(result.Succeeded);
        Assert.Equal("accounts.google.com", browser.Opened!.Host);
        Assert.Equal("https", browser.Opened.Scheme);
        var query = browser.Query;
        Assert.Equal(TestValues.ClientId, query["client_id"]);
        Assert.Equal("code", query["response_type"]);
        Assert.Equal("S256", query["code_challenge_method"]);
        Assert.Equal(43, query["code_challenge"]!.Length);
        Assert.Equal("offline", query["access_type"]);
        Assert.False(string.IsNullOrEmpty(query["state"]));
        Assert.Matches(@"^http://127\.0\.0\.1:\d+/$", query["redirect_uri"]);
        string[] scopes = query["scope"]!.Split(' ');
        Assert.Equal(3, scopes.Length);
        Assert.All(scopes, s => Assert.EndsWith(".readonly", s, StringComparison.Ordinal));
        Assert.Contains("https://www.googleapis.com/auth/googlehealth.sleep.readonly", scopes);
    }

    [Fact]
    public async Task The_code_is_exchanged_with_the_verifier_of_the_challenge_and_only_the_refresh_token_is_stored()
    {
        (GoogleHealthAccount account, Rig rig, FakeBrowser browser) = Create();
        rig.Handler.Respond = r => FakeGoogleHandler.Token(TestValues.NewRefreshToken);

        HealthSignInResult result = await account.SignInAsync(TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        RecordedRequest exchange = Assert.Single(rig.Handler.Tokens);
        IReadOnlyDictionary<string, string> form = exchange.Form;
        Assert.Equal("authorization_code", form["grant_type"]);
        Assert.Equal(TestValues.Code, form["code"]);
        Assert.Equal(TestValues.ClientId, form["client_id"]);
        Assert.Equal(TestValues.ClientSecret, form["client_secret"]);
        Assert.Equal(browser.Query["redirect_uri"], form["redirect_uri"]);
        Assert.Equal(browser.Query["code_challenge"], Pkce.Challenge(form["code_verifier"]));
        Assert.DoesNotContain("code=", exchange.Uri.Query, StringComparison.Ordinal); // secrets travel in the body, never in the URL

        Assert.Equal(TestValues.NewRefreshToken, rig.Secrets.Peek(SecretKey.GoogleRefreshToken));
        Assert.True(account.IsSignedIn);
        Assert.DoesNotContain(TestValues.Forbidden, f => result.Message.Contains(f, StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_access_token_stays_in_memory_and_is_reused_without_another_token_call()
    {
        (GoogleHealthAccount account, Rig rig, _) = Create();
        rig.Handler.Respond = r => FakeGoogleHandler.Token(TestValues.NewRefreshToken);
        await account.SignInAsync(TestContext.Current.CancellationToken);

        string token = await rig.Tokens.GetAccessTokenAsync(TestContext.Current.CancellationToken);

        Assert.Equal(TestValues.AccessToken, token);
        Assert.Single(rig.Handler.Tokens); // no refresh was needed
        Assert.DoesNotContain(TestValues.AccessToken, new[] { rig.Secrets.Peek(SecretKey.GoogleRefreshToken), rig.Secrets.Peek(SecretKey.GoogleClientId) }.Where(v => v is not null)!);
    }

    [Fact]
    public async Task A_return_with_a_wrong_state_is_ignored_without_any_token_call_or_stored_token()
    {
        (GoogleHealthAccount account, Rig rig, FakeBrowser browser) = Create();
        browser.Redirect = q => $"/?state=forged&code={TestValues.Code}";

        Task<HealthSignInResult> login = account.SignInAsync(TestContext.Current.CancellationToken);
        await browser.WhenOpened;
        await browser.Return!;

        Assert.False(login.IsCompleted); // still waiting for its own return
        rig.Time.Advance(GoogleHealthAccount.LoginTimeout + TimeSpan.FromSeconds(1));
        HealthSignInResult result = await login;

        Assert.False(result.Succeeded);
        Assert.Empty(rig.Handler.Requests);
        Assert.False(account.IsSignedIn);
        Assert.DoesNotContain(TestValues.Forbidden, f => result.Message.Contains(f, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_cancelled_consent_is_reported_and_stores_nothing()
    {
        (GoogleHealthAccount account, Rig rig, FakeBrowser browser) = Create();
        browser.Redirect = q => $"/?state={Uri.EscapeDataString(q["state"]!)}&error=access_denied";

        HealthSignInResult result = await account.SignInAsync(TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Equal("O login com o Google foi cancelado.", result.Message);
        Assert.Empty(rig.Handler.Requests);
        Assert.False(account.IsSignedIn);
    }

    [Fact]
    public async Task Missing_permissions_are_refused_and_the_token_is_not_stored()
    {
        (GoogleHealthAccount account, Rig rig, _) = Create();
        rig.Handler.Respond = r => FakeGoogleHandler.Token(TestValues.NewRefreshToken, scopes: GoogleOAuth.Scopes[0]);

        HealthSignInResult result = await account.SignInAsync(TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Contains("permissões", result.Message, StringComparison.Ordinal);
        Assert.False(account.IsSignedIn);
    }

    [Fact]
    public async Task An_answer_without_a_refresh_token_is_refused()
    {
        (GoogleHealthAccount account, Rig rig, _) = Create();
        rig.Handler.Respond = r => FakeGoogleHandler.Token(refreshToken: null);

        HealthSignInResult result = await account.SignInAsync(TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.False(account.IsSignedIn);
    }

    [Fact]
    public async Task Google_refusing_the_client_gives_a_safe_message()
    {
        (GoogleHealthAccount account, Rig rig, _) = Create();
        rig.Handler.Respond = r => FakeGoogleHandler.Json("""{"error":"invalid_client","error_description":"The OAuth client was not found."}""", HttpStatusCode.Unauthorized);

        HealthSignInResult result = await account.SignInAsync(TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Contains("Client ID", result.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(TestValues.Forbidden, f => result.Message.Contains(f, StringComparison.Ordinal));
        Assert.DoesNotContain("not found", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_a_client_id_it_asks_for_one_and_never_opens_the_browser()
    {
        (GoogleHealthAccount account, _, FakeBrowser browser) = Create(new FakeSecretStore());

        HealthSignInResult result = await account.SignInAsync(TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Contains("Client ID", result.Message, StringComparison.Ordinal);
        Assert.Null(browser.Opened);
    }

    [Fact]
    public async Task The_login_times_out_after_five_minutes_on_the_fake_clock_and_closes_the_port()
    {
        (GoogleHealthAccount account, Rig rig, FakeBrowser browser) = Create();
        browser.Redirect = null; // the user never comes back

        Task<HealthSignInResult> login = account.SignInAsync(TestContext.Current.CancellationToken);
        await browser.WhenOpened;

        Assert.False(login.IsCompleted);
        rig.Time.Advance(GoogleHealthAccount.LoginTimeout + TimeSpan.FromSeconds(1));
        HealthSignInResult result = await login;

        Assert.False(result.Succeeded);
        Assert.Contains("a tempo", result.Message, StringComparison.Ordinal);
        int port = new Uri(browser.Query["redirect_uri"]!).Port;
        using var late = new TcpClient();
        await Assert.ThrowsAnyAsync<SocketException>(async () => await late.ConnectAsync(IPAddress.Loopback, port, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_fixed_port_from_the_settings_is_used_for_the_redirect()
    {
        int free;
        using (var probe = new TcpListener(IPAddress.Loopback, 0))
        {
            probe.Start();
            free = ((IPEndPoint)probe.LocalEndpoint).Port;
        }

        (GoogleHealthAccount account, Rig rig, FakeBrowser browser) = Create(settings: new AllstatsSettings { Health = new HealthSettings { LoopbackPort = free } });
        rig.Handler.Respond = r => FakeGoogleHandler.Token(TestValues.NewRefreshToken);

        HealthSignInResult result = await account.SignInAsync(TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.Equal($"http://127.0.0.1:{free}/", browser.Query["redirect_uri"]);
    }

    [Fact]
    public async Task Signing_out_deletes_the_token_from_the_vault_and_asks_google_to_revoke_it()
    {
        (GoogleHealthAccount account, Rig rig, _) = Create(FakeSecretStore.Configured());
        Assert.True(account.IsSignedIn);

        bool revoked = await account.SignOutAsync(TestContext.Current.CancellationToken);

        Assert.True(revoked);
        Assert.False(account.IsSignedIn);
        Assert.Null(rig.Secrets.Peek(SecretKey.GoogleRefreshToken));
        RecordedRequest revoke = Assert.Single(rig.Handler.Requests);
        Assert.True(revoke.IsRevoke);
        Assert.Equal(TestValues.RefreshToken, revoke.Form["token"]);
        Assert.Equal(string.Empty, revoke.Uri.Query); // the token is in the body, never in the URL
    }

    [Fact]
    public async Task Signing_out_works_even_when_google_cannot_be_reached()
    {
        var rig = new Rig(FakeSecretStore.Configured());
        var account = new GoogleHealthAccount(
            new FakeSettingsStore(),
            rig.Tokens,
            new GoogleOAuthClient(new HttpClient(new ThrowingHandler(_ => new HttpRequestException("offline"))), rig.Time),
            new FakeBrowser(),
            rig.Time);

        bool revoked = await account.SignOutAsync(TestContext.Current.CancellationToken);

        Assert.False(revoked); // deleted here, but Google did not confirm
        Assert.False(account.IsSignedIn);
    }
}

public sealed class AccessTokenTests
{
    [Fact]
    public async Task The_access_token_is_renewed_from_the_refresh_token_only_when_it_runs_out()
    {
        using var rig = new Rig();

        await rig.Tokens.GetAccessTokenAsync(TestContext.Current.CancellationToken);
        await rig.Tokens.GetAccessTokenAsync(TestContext.Current.CancellationToken);
        Assert.Single(rig.Handler.Tokens);

        rig.Time.Advance(TimeSpan.FromMinutes(59)); // inside the two-minute safety margin
        await rig.Tokens.GetAccessTokenAsync(TestContext.Current.CancellationToken);

        Assert.Equal(2, rig.Handler.Tokens.Count);
        IReadOnlyDictionary<string, string> form = rig.Handler.Tokens[1].Form;
        Assert.Equal("refresh_token", form["grant_type"]);
        Assert.Equal(TestValues.RefreshToken, form["refresh_token"]);
        Assert.Equal(TestValues.ClientId, form["client_id"]);
    }

    [Fact]
    public async Task Invalid_grant_deletes_the_vault_token_and_every_later_call_says_to_sign_in_again_without_asking_google()
    {
        using var rig = new Rig();
        rig.Handler.Respond = r => FakeGoogleHandler.InvalidGrant();

        OAuthException first = await Assert.ThrowsAsync<OAuthException>(() => rig.Tokens.GetAccessTokenAsync(TestContext.Current.CancellationToken));
        OAuthException second = await Assert.ThrowsAsync<OAuthException>(() => rig.Tokens.GetAccessTokenAsync(TestContext.Current.CancellationToken));

        Assert.Equal(OAuthFailure.NeedsSignIn, first.Failure);
        Assert.Equal(OAuthFailure.NeedsSignIn, second.Failure);
        Assert.Null(rig.Secrets.Peek(SecretKey.GoogleRefreshToken));
        Assert.False(rig.Tokens.HasRefreshToken);
        Assert.Single(rig.Handler.Requests); // the second call never reached Google
        Assert.DoesNotContain(TestValues.Forbidden, f => first.Message.Contains(f, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Other_failures_keep_the_refresh_token()
    {
        using var rig = new Rig();
        rig.Handler.Respond = r => FakeGoogleHandler.Json("{}", HttpStatusCode.InternalServerError);

        OAuthException failure = await Assert.ThrowsAsync<OAuthException>(() => rig.Tokens.GetAccessTokenAsync(TestContext.Current.CancellationToken));

        Assert.Equal(OAuthFailure.Provider, failure.Failure);
        Assert.Equal(TestValues.RefreshToken, rig.Secrets.Peek(SecretKey.GoogleRefreshToken));
    }

    [Fact]
    public async Task A_429_from_the_token_endpoint_carries_the_retry_after()
    {
        using var rig = new Rig();
        rig.Handler.Respond = r =>
        {
            HttpResponseMessage response = FakeGoogleHandler.Json("{}", HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(42));
            return response;
        };

        OAuthException failure = await Assert.ThrowsAsync<OAuthException>(() => rig.Tokens.GetAccessTokenAsync(TestContext.Current.CancellationToken));

        Assert.Equal(OAuthFailure.RateLimited, failure.Failure);
        Assert.Equal(TimeSpan.FromSeconds(42), failure.RetryAfter);
    }

    [Fact]
    public async Task A_network_failure_is_a_network_error_and_keeps_the_token()
    {
        var rig = new Rig();
        var oauth = new GoogleOAuthClient(new HttpClient(new ThrowingHandler(_ => new HttpRequestException("secret-host.example.com unreachable"))), rig.Time);
        using var tokens = new GoogleAccessTokenProvider(rig.Secrets, oauth, rig.Time);

        OAuthException failure = await Assert.ThrowsAsync<OAuthException>(() => tokens.GetAccessTokenAsync(TestContext.Current.CancellationToken));

        Assert.Equal(OAuthFailure.Network, failure.Failure);
        Assert.DoesNotContain("secret-host", failure.Message, StringComparison.Ordinal);
        Assert.NotNull(rig.Secrets.Peek(SecretKey.GoogleRefreshToken));
    }
}
