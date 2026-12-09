using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Allstats.Core;
using Allstats.Core.Config;
using Allstats.Data;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using MongoDB.Driver;

namespace Allstats.Mcp.Tests.Support;

internal sealed class FakeEnvironment : IEnvironmentVariables
{
    private readonly Dictionary<string, string> _values;

    public FakeEnvironment(Dictionary<string, string> values) => _values = values;

    public string? Get(string name) => _values.GetValueOrDefault(name) is { Length: > 0 } value ? value : null;
}

internal sealed class FakeSettingsStore : ISettingsStore
{
    public FakeSettingsStore(AllstatsSettings settings) => Current = settings;

    public AllstatsSettings Current { get; }

    public event EventHandler<AllstatsSettings>? Changed;

    public Task SaveAsync(AllstatsSettings settings, CancellationToken cancellationToken = default) =>
        throw new InvalidOperationException("The MCP server never saves settings.");

    public void Reload() => Changed?.Invoke(this, Current);
}

/// <summary>
/// Lets a test choose the address a request comes from (the in-memory server has none): the <see cref="Header"/> value
/// becomes the connection's remote address, before the app's own pipeline.
/// </summary>
internal sealed class FakePeerStartupFilter : IStartupFilter
{
    public const string Header = "X-Test-Peer";

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use(async (context, nextMiddleware) =>
        {
            if (context.Request.Headers.TryGetValue(Header, out Microsoft.Extensions.Primitives.StringValues peer))
            {
                context.Connection.RemoteIpAddress = IPAddress.Parse(peer.ToString());
            }

            await nextMiddleware(context);
        });
        next(app);
    };
}

/// <summary>Collects every log line of every category.</summary>
internal sealed class CapturingLoggerProvider : ILoggerProvider
{
    public ConcurrentQueue<string> Lines { get; } = new();

    public ILogger CreateLogger(string categoryName) => new Logger(categoryName, Lines);

    public void Dispose()
    {
    }

    private sealed class Logger(string category, ConcurrentQueue<string> lines) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            lines.Enqueue($"{category} {logLevel} {formatter(state, exception)} {exception}");
    }
}

/// <summary>
/// A fresh database seeded through the writer side of the Data layer (which creates the data key mark), and the MCP server
/// hosted in memory over it. The clock is fixed at 2026-03-20 12:00 UTC with a UTC local time zone.
/// </summary>
internal sealed class McpHost : IAsyncDisposable
{
    public const string Token = "test-token-0123456789-abcdefghij";
    public static readonly DateTimeOffset Now = new(2026, 3, 20, 12, 0, 0, TimeSpan.Zero);

    private readonly MongoFixture _mongo;
    private readonly ServiceProvider _writer;
    private WebApplicationFactory<Program>? _factory;

    public McpHost(MongoFixture mongo, string? databaseName = null)
    {
        _mongo = mongo;
        DatabaseName = databaseName ?? "t_" + Guid.NewGuid().ToString("N")[..16];
        Time = new FakeTimeProvider(Now);
        DataKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

        var vault = new InMemorySecretVault();
        vault.Write(SecretCatalog.VaultName(SecretKey.DataKey), DataKey);
        vault.Write(SecretCatalog.VaultName(SecretKey.MongoConnectionString), mongo.ConnectionString);
        var services = new ServiceCollection();
        services.AddSingleton<ISecretVault>(vault);
        services.AddSingleton<IEnvironmentVariables>(new FakeEnvironment([]));
        services.AddSingleton<ISettingsStore>(new FakeSettingsStore(new AllstatsSettings { DatabaseName = DatabaseName }));
        services.AddSingleton<TimeProvider>(Time);
        services.AddAllstatsCore();
        services.AddAllstatsData();
        _writer = services.BuildServiceProvider();
    }

    public string DatabaseName { get; }

    public string DataKey { get; }

    public FakeTimeProvider Time { get; }

    public CapturingLoggerProvider Logs { get; } = new();

    /// <summary>The writer side: repositories as the collectors use them.</summary>
    public IServiceProvider Writer => _writer;

    public IMongoDatabase RawDatabase => new MongoClient(_mongo.ConnectionString).GetDatabase(DatabaseName);

    /// <summary>Creates the indexes and the data key mark, as the app does on first start.</summary>
    public async Task<McpHost> InitializedAsync()
    {
        await _writer.GetRequiredService<DatabaseInitializer>().InitializeAsync(TestContext.Current.CancellationToken);
        return this;
    }

    public T Repo<T>()
        where T : notnull => _writer.GetRequiredService<T>();

    /// <summary>Starts the MCP server. <paramref name="environment"/> overrides or removes (empty value) variables.</summary>
    public HttpClient StartServer(Dictionary<string, string>? environment = null)
    {
        var values = new Dictionary<string, string>
        {
            ["ALLSTATS_MONGO_URI"] = _mongo.ConnectionString,
            ["ALLSTATS_DATA_KEY"] = DataKey,
            ["ALLSTATS_MCP_TOKEN_SHA256"] = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Token))),
        };
        foreach ((string name, string value) in environment ?? [])
        {
            values[name] = value;
        }

        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Production");
            builder.ConfigureLogging(logging => logging.ClearProviders().AddProvider(Logs).SetMinimumLevel(LogLevel.Trace));
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IEnvironmentVariables>();
                services.AddSingleton<IEnvironmentVariables>(new FakeEnvironment(values));
                services.RemoveAll<ISettingsStore>();
                services.AddSingleton<ISettingsStore>(new FakeSettingsStore(new AllstatsSettings { DatabaseName = DatabaseName }));
                services.RemoveAll<TimeProvider>();
                services.AddSingleton<TimeProvider>(Time);
                services.AddSingleton<IStartupFilter>(new FakePeerStartupFilter());
            });
        });
        return _factory.CreateClient();
    }

    /// <summary>The access log lines, in order.</summary>
    public string[] AccessLog() =>
        Logs.Lines.Where(l => l.StartsWith(Allstats.Mcp.Hosting.AccessLogMiddleware.Category + " ", StringComparison.Ordinal)).ToArray();

    public static HttpRequestMessage Rpc(string method, object? parameters = null, string? token = Token, int id = 1)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = new StringContent(
                JsonSerializer.Serialize(new { jsonrpc = "2.0", id, method, @params = parameters ?? new { } }),
                Encoding.UTF8,
                "application/json"),
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return request;
    }

    /// <summary>Sends a JSON-RPC request and returns the <c>result</c> (or <c>error</c>) element of the answer.</summary>
    public static async Task<JsonElement> SendAsync(HttpClient client, string method, object? parameters = null)
    {
        using HttpResponseMessage response = await client.SendAsync(Rpc(method, parameters), TestContext.Current.CancellationToken);
        string body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.True(response.IsSuccessStatusCode, $"HTTP {(int)response.StatusCode}: {body}");
        string json = body.TrimStart().StartsWith('{')
            ? body
            : string.Join('\n', body.Split('\n').Where(l => l.StartsWith("data:", StringComparison.Ordinal)).Select(l => l[5..].Trim()));
        using JsonDocument document = JsonDocument.Parse(json);
        return document.RootElement.TryGetProperty("result", out JsonElement result)
            ? result.Clone()
            : document.RootElement.GetProperty("error").Clone();
    }

    /// <summary>Calls a tool. Returns the parsed JSON text of a successful call, or throws with the tool's error text.</summary>
    public static async Task<JsonElement> CallAsync(HttpClient client, string tool, object? arguments = null)
    {
        (bool isError, string text) = await CallRawAsync(client, tool, arguments);
        Assert.False(isError, $"{tool} failed: {text}");
        using JsonDocument document = JsonDocument.Parse(text);
        return document.RootElement.Clone();
    }

    /// <summary>Calls a tool and returns whether it failed and its text.</summary>
    public static async Task<(bool IsError, string Text)> CallRawAsync(HttpClient client, string tool, object? arguments = null)
    {
        JsonElement result = await SendAsync(client, "tools/call", new { name = tool, arguments = arguments ?? new { } });
        bool isError = result.TryGetProperty("isError", out JsonElement flag) && flag.GetBoolean();
        string text = result.GetProperty("content")[0].GetProperty("text").GetString()!;
        return (isError, text);
    }

    public async ValueTask DisposeAsync()
    {
        if (_factory is not null)
        {
            await _factory.DisposeAsync();
        }

        await _writer.DisposeAsync();
        await new MongoClient(_mongo.ConnectionString).DropDatabaseAsync(DatabaseName);
    }
}
