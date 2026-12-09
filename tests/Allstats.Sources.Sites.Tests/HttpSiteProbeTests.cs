using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Allstats.Sources.Sites.Uptime;

namespace Allstats.Sources.Sites.Tests;

/// <summary>The real probe against a throw-away server on the loopback interface: no traffic leaves the machine.</summary>
public sealed class HttpSiteProbeTests : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly List<Task> _handlers = [];
    private Func<string, string, Task<string?>> _respond = (_, _) => Task.FromResult<string?>("HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
    private X509Certificate2? _serverCertificate;
    private int _accepted;

    // The tests' server is on the loopback interface, which the real probe never contacts.
    private static bool LoopbackOnly(IPAddress address) => address.Equals(IPAddress.Loopback) || address.Equals(IPAddress.IPv6Loopback);

    private static HttpSiteProbe Probe(TimeProvider? time = null, TimeSpan? timeout = null) =>
        new(time ?? TimeProvider.System, timeout ?? HttpSiteProbe.Timeout, LoopbackOnly);

    public HttpSiteProbeTests()
    {
        _listener.Start();
        _handlers.Add(AcceptLoopAsync());
    }

    private int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _listener.Stop();
        try
        {
            await Task.WhenAll(_handlers);
        }
        catch (Exception)
        {
            // The server loop ends with the listener.
        }

        _serverCertificate?.Dispose();
        _stop.Dispose();
    }

    private static string Redirect(int code, string location) =>
        $"HTTP/1.1 {code} Moved\r\nLocation: {location}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";

    private async Task AcceptLoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_stop.Token);
                Interlocked.Increment(ref _accepted);
            }
            catch (Exception)
            {
                return;
            }

            lock (_handlers)
            {
                _handlers.Add(ServeAsync(client));
            }
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                Stream stream = client.GetStream();
                if (_serverCertificate is not null)
                {
                    var tls = new SslStream(stream);
                    await tls.AuthenticateAsServerAsync(_serverCertificate);
                    stream = tls;
                }

                var buffer = new byte[4096];
                int read = await stream.ReadAsync(buffer, _stop.Token);
                string[] first = Encoding.ASCII.GetString(buffer, 0, read).Split("\r\n")[0].Split(' ');
                string? answer = await _respond(first[0], first[1]);
                if (answer is not null)
                {
                    await stream.WriteAsync(Encoding.ASCII.GetBytes(answer), _stop.Token);
                    await stream.FlushAsync(_stop.Token);
                }
            }
            catch (Exception)
            {
                // A client that gave up (a failed handshake, a timeout) is expected here.
            }
        }
    }

    private Uri Url(string path = "/") => new($"http://127.0.0.1:{Port}{path}");

    [Fact]
    public async Task A_200_is_up_with_a_latency_and_no_certificate_over_plain_http()
    {
        SiteProbeResult result = await Probe().ProbeAsync(Url(), TestContext.Current.CancellationToken);

        Assert.Equal(200, result.HttpStatus);
        Assert.True(result.IsUp);
        Assert.NotNull(result.Latency);
        Assert.True(result.Latency >= TimeSpan.Zero);
        Assert.Null(result.CertificateNotAfter);
    }

    [Fact]
    public async Task The_latency_comes_from_the_time_provider()
    {
        var time = new Microsoft.Extensions.Time.Testing.FakeTimeProvider();
        _respond = (_, _) =>
        {
            time.Advance(TimeSpan.FromMilliseconds(250));
            return Task.FromResult<string?>("HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
        };

        SiteProbeResult result = await Probe(time).ProbeAsync(Url(), TestContext.Current.CancellationToken);

        Assert.Equal(TimeSpan.FromMilliseconds(250), result.Latency);
    }

    [Theory]
    [InlineData(404)]
    [InlineData(500)]
    [InlineData(503)]
    public async Task An_error_status_is_down_and_still_reports_the_status(int status)
    {
        _respond = (_, _) => Task.FromResult<string?>($"HTTP/1.1 {status} X\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");

        SiteProbeResult result = await Probe().ProbeAsync(Url(), TestContext.Current.CancellationToken);

        Assert.Equal(status, result.HttpStatus);
        Assert.False(result.IsUp);
    }

    [Fact]
    public async Task Redirects_are_followed_and_the_final_status_is_reported()
    {
        _respond = (_, path) => Task.FromResult<string?>(path switch
        {
            "/" => Redirect(301, "/um"),
            "/um" => Redirect(302, "/dois"),
            _ => "HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n",
        });

        SiteProbeResult result = await Probe().ProbeAsync(Url(), TestContext.Current.CancellationToken);

        Assert.Equal(200, result.HttpStatus);
    }

    [Fact]
    public async Task At_most_five_redirects_are_followed_and_a_loop_ends_on_the_last_3xx_which_still_counts_as_up()
    {
        int requests = 0;
        _respond = (_, _) =>
        {
            Interlocked.Increment(ref requests);
            return Task.FromResult<string?>(Redirect(302, "/outra"));
        };

        SiteProbeResult result = await Probe().ProbeAsync(Url(), TestContext.Current.CancellationToken);

        Assert.Equal(6, requests); // the first request and five redirects
        Assert.Equal(302, result.HttpStatus);
        Assert.True(result.IsUp);
    }

    [Fact]
    public async Task By_default_a_site_on_the_machine_itself_is_down_and_never_contacted()
    {
        SiteProbeResult result = await new HttpSiteProbe(TimeProvider.System).ProbeAsync(Url(), TestContext.Current.CancellationToken);
        SiteProbeResult named = await new HttpSiteProbe(TimeProvider.System)
            .ProbeAsync(new Uri($"http://localhost:{Port}/"), TestContext.Current.CancellationToken);

        Assert.Null(result.HttpStatus);
        Assert.Null(named.HttpStatus);
        Assert.False(result.IsUp);
        Assert.Equal(0, Volatile.Read(ref _accepted));
    }

    [Fact]
    public async Task A_redirect_is_checked_too_and_one_to_an_address_the_filter_refuses_is_not_followed()
    {
        // A second server on another loopback address, which the filter of the first probe refuses.
        var other = new TcpListener(IPAddress.Parse("127.0.0.2"), 0);
        other.Start();
        try
        {
            int otherPort = ((IPEndPoint)other.LocalEndpoint).Port;
            _respond = (_, _) => Task.FromResult<string?>(Redirect(302, $"http://127.0.0.2:{otherPort}/"));

            SiteProbeResult refused = await Probe().ProbeAsync(Url(), TestContext.Current.CancellationToken);

            Assert.Null(refused.HttpStatus);
            Assert.False(other.Pending()); // no connection reached the second server

            Task answer = Task.Run(async () =>
            {
                using TcpClient client = await other.AcceptTcpClientAsync(TestContext.Current.CancellationToken);
                NetworkStream stream = client.GetStream();
                _ = await stream.ReadAsync(new byte[4096], TestContext.Current.CancellationToken);
                await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"), TestContext.Current.CancellationToken);
            }, TestContext.Current.CancellationToken);
            var allowsBoth = new HttpSiteProbe(TimeProvider.System, HttpSiteProbe.Timeout, a => LoopbackOnly(a) || a.Equals(IPAddress.Parse("127.0.0.2")));
            SiteProbeResult followed = await allowsBoth.ProbeAsync(Url(), TestContext.Current.CancellationToken);
            await answer;

            Assert.Equal(200, followed.HttpStatus);
        }
        finally
        {
            other.Stop();
        }
    }

    [Fact]
    public async Task A_refused_connection_is_down_not_an_exception()
    {
        _listener.Stop();

        SiteProbeResult result = await Probe().ProbeAsync(Url(), TestContext.Current.CancellationToken);

        Assert.Null(result.HttpStatus);
        Assert.Null(result.Latency);
        Assert.False(result.IsUp);
    }

    [Fact]
    public async Task A_server_that_never_answers_times_out_as_down()
    {
        _respond = async (_, _) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(30), _stop.Token);
            return null;
        };

        SiteProbeResult result = await Probe(timeout: TimeSpan.FromMilliseconds(300))
            .ProbeAsync(Url(), TestContext.Current.CancellationToken);

        Assert.Null(result.HttpStatus);
        Assert.False(result.IsUp);
    }

    [Fact]
    public async Task Cancelling_the_run_is_not_reported_as_a_site_down()
    {
        _respond = async (_, _) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(30), _stop.Token);
            return null;
        };
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Probe().ProbeAsync(Url(), cancellation.Token));
    }

    [Fact]
    public async Task An_untrusted_certificate_keeps_the_normal_validation_so_the_site_is_down_but_the_expiry_is_known()
    {
        DateTimeOffset expires = DateTimeOffset.UtcNow.AddDays(20);
        _serverCertificate = CertificateCaptureTests.SelfSigned("localhost", DateTimeOffset.UtcNow.AddDays(-5), expires);

        SiteProbeResult result = await Probe()
            .ProbeAsync(new Uri($"https://localhost:{Port}/"), TestContext.Current.CancellationToken);

        Assert.Null(result.HttpStatus); // a self-signed certificate is not trusted: the handshake fails
        Assert.False(result.IsUp);
        Assert.NotNull(result.CertificateNotAfter);
        Assert.True(Math.Abs((result.CertificateNotAfter.Value - expires).TotalSeconds) < 2);
    }
}
