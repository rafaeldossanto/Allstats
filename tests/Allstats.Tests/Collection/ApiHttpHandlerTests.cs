using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using Allstats.Core.Collection;

namespace Allstats.Tests.Collection;

/// <summary>The API handler against two throw-away servers on the loopback interface: no traffic leaves the machine.</summary>
public sealed class ApiHttpHandlerTests
{
    [Theory]
    [InlineData(302)]
    [InlineData(307)]
    [InlineData(308)]
    public async Task A_redirect_comes_back_as_a_status_and_the_key_and_the_body_never_reach_the_other_host(int status)
    {
        var api = new TcpListener(IPAddress.Loopback, 0);
        var other = new TcpListener(IPAddress.Loopback, 0);
        api.Start();
        other.Start();
        try
        {
            int otherPort = ((IPEndPoint)other.LocalEndpoint).Port;
            Task<string> served = Task.Run(async () =>
            {
                using TcpClient client = await api.AcceptTcpClientAsync(TestContext.Current.CancellationToken);
                NetworkStream stream = client.GetStream();
                byte[] buffer = new byte[8192];
                int read = await stream.ReadAsync(buffer, TestContext.Current.CancellationToken);
                string answer = $"HTTP/1.1 {status} Moved\r\nLocation: http://127.0.0.1:{otherPort}/token\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(answer), TestContext.Current.CancellationToken);
                return Encoding.ASCII.GetString(buffer, 0, read);
            }, TestContext.Current.CancellationToken);

            using var http = new HttpClient(ApiHttpHandler.Create());
            using var request = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{((IPEndPoint)api.LocalEndpoint).Port}/token")
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["client_secret"] = "fictitious-secret" }),
            };
            request.Headers.Add("X-API-KEY", "fictitious-key");
            using HttpResponseMessage response = await http.SendAsync(request, TestContext.Current.CancellationToken);

            Assert.Equal(status, (int)response.StatusCode);
            Assert.Contains("X-API-KEY", await served, StringComparison.Ordinal); // the API itself did get the call
            Assert.False(other.Pending()); // nothing went on to the other host
        }
        finally
        {
            api.Stop();
            other.Stop();
        }
    }

    [Fact]
    public void Connections_are_renewed_so_dns_changes_are_seen()
    {
        using SocketsHttpHandler handler = ApiHttpHandler.Create();

        Assert.False(handler.AllowAutoRedirect);
        Assert.Equal(TimeSpan.FromMinutes(5), handler.PooledConnectionLifetime);
    }
}
