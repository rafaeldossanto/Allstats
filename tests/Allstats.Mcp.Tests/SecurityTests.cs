using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Allstats.Core.Config;
using Allstats.Core.Security;
using Allstats.Mcp.Hosting;
using Allstats.Mcp.Tests.Support;
using MongoDB.Driver;

namespace Allstats.Mcp.Tests;

public sealed class SecurityTests(MongoFixture mongo)
{
    [Fact]
    public async Task Liveness_answers_without_a_token()
    {
        await using McpHost host = await new McpHost(mongo).InitializedAsync();
        HttpClient client = host.StartServer();

        HttpResponseMessage response = await client.GetAsync("/healthz", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("ok", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("wrong-token")]
    [InlineData("")]
    public async Task Mcp_rejects_a_missing_or_wrong_token(string? token)
    {
        await using McpHost host = await new McpHost(mongo).InitializedAsync();
        HttpClient client = host.StartServer();

        HttpResponseMessage response = await client.SendAsync(McpHost.Rpc("tools/list", token: token), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("Bearer", response.Headers.WwwAuthenticate.ToString());
        Assert.Equal("{}", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Unknown_paths_also_need_the_token()
    {
        await using McpHost host = await new McpHost(mongo).InitializedAsync();
        HttpClient client = host.StartServer();

        HttpResponseMessage response = await client.GetAsync("/qualquer", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Requests_over_the_rate_limit_get_429()
    {
        await using McpHost host = await new McpHost(mongo).InitializedAsync();
        HttpClient client = host.StartServer(new() { [McpServerConfig.RequestsPerMinuteVariable] = "3" });

        var statuses = new List<HttpStatusCode>();
        for (int i = 0; i < 4; i++)
        {
            statuses.Add((await client.SendAsync(McpHost.Rpc("tools/list"), TestContext.Current.CancellationToken)).StatusCode);
        }

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.TooManyRequests], statuses);
    }

    [Fact]
    public async Task The_body_of_a_caller_without_the_token_is_never_read()
    {
        await using McpHost host = await new McpHost(mongo).InitializedAsync();
        HttpClient client = host.StartServer();

        HttpResponseMessage refused = await client.SendAsync(
            McpHost.Rpc("tools/call", new { name = "allstats_status", arguments = new { } }, token: "wrong"), TestContext.Current.CancellationToken);
        await McpHost.CallRawAsync(client, "allstats_status");

        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        string[] log = host.AccessLog();
        Assert.Single(log, l => l.Contains("POST /mcp rpc=- tool=- status=401", StringComparison.Ordinal));
        Assert.Single(log, l => l.Contains("POST /mcp rpc=tools/call tool=allstats_status status=200", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_body_over_the_peek_limit_is_served_and_logged_without_its_method()
    {
        await using McpHost host = await new McpHost(mongo).InitializedAsync();
        HttpClient client = host.StartServer();
        string padding = new('x', Allstats.Mcp.Hosting.JsonRpcPeekMiddleware.MaxPeekBytes);

        // Without Content-Length, so the size is known only by reading: the peek stops one byte past the limit.
        HttpResponseMessage small = await client.SendAsync(await WithoutLengthAsync(McpHost.Rpc("tools/list")), TestContext.Current.CancellationToken);
        HttpResponseMessage large = await client.SendAsync(
            await WithoutLengthAsync(McpHost.Rpc("tools/list", new { _meta = new { padding } })), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, small.StatusCode);
        Assert.Equal(HttpStatusCode.OK, large.StatusCode);
        Assert.Contains("\"tools\"", await large.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
        string[] log = host.AccessLog();
        Assert.Single(log, l => l.Contains("POST /mcp rpc=tools/list tool=- status=200", StringComparison.Ordinal));
        Assert.Single(log, l => l.Contains("POST /mcp rpc=- tool=- status=200", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Requests_over_the_concurrency_limit_wait_their_turn()
    {
        await using McpHost host = await new McpHost(mongo).InitializedAsync();
        HttpClient client = host.StartServer();

        HttpResponseMessage[] responses = await Task.WhenAll(Enumerable.Range(0, McpApp.MaxConcurrentRequests * 3)
            .Select(_ => client.SendAsync(McpHost.Rpc("tools/list"), TestContext.Current.CancellationToken)));

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
    }

    [Fact]
    public async Task A_forwarded_address_counts_only_from_the_trusted_proxy()
    {
        await using McpHost host = await new McpHost(mongo).InitializedAsync();
        HttpClient client = host.StartServer(new()
        {
            [McpServerConfig.TrustProxyVariable] = "true",
            [McpServerConfig.TrustedProxiesVariable] = "10.250.89.2",
        });

        await client.SendAsync(Health(peer: "203.0.113.9", forwardedFor: "198.51.100.7"), TestContext.Current.CancellationToken);
        await client.SendAsync(Health(peer: "::ffff:10.250.89.2", forwardedFor: "198.51.100.8"), TestContext.Current.CancellationToken);

        string[] log = host.AccessLog();
        Assert.Single(log, l => l.Contains("client=203.0.113.9", StringComparison.Ordinal));
        Assert.DoesNotContain(log, l => l.Contains("client=198.51.100.7", StringComparison.Ordinal));
        Assert.Single(log, l => l.Contains("client=198.51.100.8", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("")]
    [InlineData("10")]
    [InlineData("proxy.example.com")]
    [InlineData("10.250.89.2/29")]
    public void Trusting_a_proxy_needs_its_address(string proxies)
    {
        var error = Assert.Throws<AllstatsConfigurationException>(() => McpServerConfig.FromEnvironment(new FakeEnvironment(new()
        {
            [McpServerConfig.TokenHashVariable] = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData("abc"u8)),
            [McpServerConfig.TrustProxyVariable] = "true",
            [McpServerConfig.TrustedProxiesVariable] = proxies,
        })));

        Assert.Contains(McpServerConfig.TrustedProxiesVariable, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Trusted_proxies_are_addresses_or_ranges()
    {
        McpServerConfig config = McpServerConfig.FromEnvironment(new FakeEnvironment(new()
        {
            [McpServerConfig.TokenHashVariable] = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData("abc"u8)),
            [McpServerConfig.TrustProxyVariable] = "true",
            [McpServerConfig.TrustedProxiesVariable] = "10.250.89.2, 172.18.0.0/16,::1",
        }));

        Assert.Equal(["10.250.89.2/32", "172.18.0.0/16", "::1/128"], config.TrustedProxies.Select(n => n.ToString()));
    }

    [Fact]
    public async Task The_server_refuses_to_start_without_a_token_hash()
    {
        await using McpHost host = await new McpHost(mongo).InitializedAsync();

        var error = Assert.Throws<AllstatsConfigurationException>(() => host.StartServer(new() { [McpServerConfig.TokenHashVariable] = "" }));

        Assert.Contains(McpServerConfig.TokenHashVariable, error.Message);
    }

    [Fact]
    public async Task The_server_refuses_to_start_with_another_data_key()
    {
        await using McpHost host = await new McpHost(mongo).InitializedAsync();
        string otherKey = Convert.ToBase64String(new byte[32]);

        var error = Assert.Throws<DataKeyException>(() => host.StartServer(new() { ["ALLSTATS_DATA_KEY"] = otherKey }));

        Assert.DoesNotContain(otherKey, error.Message);
        Assert.DoesNotContain(host.DataKey, string.Join('\n', host.Logs.Lines));
    }

    [Fact]
    public async Task The_server_refuses_to_start_on_a_database_without_a_key_mark_and_writes_nothing()
    {
        await using McpHost host = new(mongo);

        Assert.Throws<DataKeyException>(() => host.StartServer());

        List<string> collections = await (await host.RawDatabase.ListCollectionNamesAsync(cancellationToken: TestContext.Current.CancellationToken))
            .ToListAsync(TestContext.Current.CancellationToken);
        Assert.Empty(collections);
    }

    [Fact]
    public async Task The_logs_never_hold_the_token_a_description_or_a_health_value()
    {
        await using McpHost host = await new McpHost(mongo).InitializedAsync();
        await Seed.AllAsync(host);
        await Seed.ExtrasAsync(host);
        HttpClient client = host.StartServer();

        foreach (string tool in ToolTests.AllTools)
        {
            object arguments = tool switch
            {
                "health_rollups" or "health_points" => new { type = tool == "health_points" ? "sleep" : "heart-rate", from = "2026-03-01", to = "2026-03-20" },
                "health_intraday" => new { type = "heart-rate", date = "2026-03-20" },
                "strava_activity" => new { activity_id = 9001 },
                _ => new { },
            };
            await McpHost.CallRawAsync(client, tool, arguments);
        }

        await McpHost.CallRawAsync(client, "finance_transactions", new { query = "padaria", category = "Alimentação" });
        await McpHost.SendAsync(client, "prompts/get", new { name = "revisao_financeira", arguments = new { month = "2026-02" } });
        await McpHost.SendAsync(client, "resources/read", new { uri = "allstats://guia" });
        await client.SendAsync(McpHost.Rpc("tools/list", token: "wrong"), TestContext.Current.CancellationToken);

        string logs = string.Join('\n', host.Logs.Lines);
        Assert.Contains("tool=finance_transactions", logs);
        Assert.Contains("tool=finance_spending", logs);
        Assert.Contains("rpc=prompts/get tool=revisao_financeira", logs);
        Assert.DoesNotContain("padaria", logs, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Seed.Streaming, logs);
        Assert.DoesNotContain("Salário Empresa Exemplo", logs);
        Assert.Contains("status=401", logs);
        Assert.DoesNotContain(McpHost.Token, logs);
        Assert.DoesNotContain(Seed.Description, logs);
        Assert.DoesNotContain(Seed.Merchant, logs);
        Assert.DoesNotContain(Seed.SleepPointMarker, logs);
        Assert.DoesNotContain(Seed.ActivityName, logs);
        Assert.DoesNotContain(Seed.RestingHeartRate.ToString(System.Globalization.CultureInfo.InvariantCulture), logs);
        Assert.DoesNotContain(host.DataKey, logs);
    }

    [Fact]
    public void A_token_check_accepts_only_the_exact_token()
    {
        McpServerConfig config = McpServerConfig.FromEnvironment(new FakeEnvironment(new()
        {
            [McpServerConfig.TokenHashVariable] = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData("abc"u8)),
        }));
        var check = new BearerTokenCheck(config);

        Assert.True(check.IsAuthorized("Bearer abc"));
        Assert.True(check.IsAuthorized("bearer abc"));
        Assert.False(check.IsAuthorized("Bearer abcd"));
        Assert.False(check.IsAuthorized("Basic abc"));
        Assert.False(check.IsAuthorized("Bearer "));
        Assert.False(check.IsAuthorized(null));
    }

    [Theory]
    [InlineData("not-hex")]
    [InlineData("abcd")]
    public void A_malformed_token_hash_is_refused_without_echoing_it(string value)
    {
        var error = Assert.Throws<AllstatsConfigurationException>(() =>
            McpServerConfig.FromEnvironment(new FakeEnvironment(new() { [McpServerConfig.TokenHashVariable] = value })));

        Assert.DoesNotContain(value, error.Message);
    }

    private static HttpRequestMessage Health(string peer, string forwardedFor)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, McpApp.HealthPath);
        request.Headers.Add(FakePeerStartupFilter.Header, peer);
        request.Headers.Add("X-Forwarded-For", forwardedFor);
        return request;
    }

    private static async Task<HttpRequestMessage> WithoutLengthAsync(HttpRequestMessage request)
    {
        byte[] body = await request.Content!.ReadAsByteArrayAsync(TestContext.Current.CancellationToken);
        request.Content = new UnknownLengthContent(body);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        return request;
    }

    private sealed class UnknownLengthContent(byte[] body) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context) => stream.WriteAsync(body).AsTask();

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    [Fact]
    public async Task Every_tool_is_marked_read_only_and_not_destructive_with_a_title()
    {
        await using McpHost host = await new McpHost(mongo).InitializedAsync();
        HttpClient client = host.StartServer();

        JsonElement result = await McpHost.SendAsync(client, "tools/list");

        foreach (JsonElement tool in result.GetProperty("tools").EnumerateArray())
        {
            string name = tool.GetProperty("name").GetString()!;
            JsonElement annotations = tool.GetProperty("annotations");
            Assert.True(annotations.GetProperty("readOnlyHint").GetBoolean(), name);
            Assert.False(annotations.GetProperty("destructiveHint").GetBoolean(), name);
            Assert.False(annotations.GetProperty("openWorldHint").GetBoolean(), name);
            Assert.False(string.IsNullOrWhiteSpace(tool.GetProperty("title").GetString()), name);
            Assert.True(name.Length <= 64, name);
            Assert.False(string.IsNullOrWhiteSpace(tool.GetProperty("description").GetString()), name);
        }
    }
}
