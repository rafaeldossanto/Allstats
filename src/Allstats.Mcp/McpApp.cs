using System.Net;
using System.Threading.RateLimiting;
using Allstats.Core;
using Allstats.Core.Config;
using Allstats.Data;
using Allstats.Mcp.Hosting;
using Allstats.Mcp.Tools;
using Microsoft.AspNetCore.HttpOverrides;

namespace Allstats.Mcp;

/// <summary>Builds the read-only MCP server: config, data layer, security middleware and the tools.</summary>
public static class McpApp
{
    /// <summary>The MCP endpoint.</summary>
    public const string McpPath = "/mcp";

    /// <summary>The unauthenticated liveness endpoint.</summary>
    public const string HealthPath = "/healthz";

    /// <summary>Largest request body accepted.</summary>
    public const long MaxRequestBodyBytes = 1024 * 1024;

    /// <summary>Builds the app.</summary>
    public static WebApplication Build(string[] args)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.AddServerHeader = false;
            options.Limits.MaxRequestBodySize = MaxRequestBodyBytes;
        });

        // The MCP SDK logs whole messages (tool arguments and results, which are personal data) at Debug and Trace, and
        // ASP.NET Core logs request details at Debug. Only warnings pass from them; the access log is our own category.
        builder.Logging.AddFilter("ModelContextProtocol", LogLevel.Warning);
        builder.Logging.AddFilter("Microsoft.Extensions.AI", LogLevel.Warning);
        builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
        builder.Logging.AddFilter("MongoDB", LogLevel.Warning);

        ConfigureServices(builder.Services);
        WebApplication app = builder.Build();
        ConfigurePipeline(app);
        return app;
    }

    private static void ConfigureServices(IServiceCollection services)
    {
        // The server never uses a credential vault: secrets come only from the environment, on every platform.
        services.AddSingleton<ISecretVault, UnsupportedSecretVault>();
        services.AddAllstatsCore();
        services.AddAllstatsData();
        services.AddSingleton(sp => McpServerConfig.FromEnvironment(sp.GetRequiredService<IEnvironmentVariables>()));
        services.AddSingleton<BearerTokenCheck>();
        services.AddSingleton<FieldReader>();
        services.AddHostedService<ReadOnlyStartup>();

        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
            {
                McpServerConfig config = context.RequestServices.GetRequiredService<McpServerConfig>();
                string client = ClientAddress(context);
                return RateLimitPartition.GetFixedWindowLimiter(client, _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = config.RequestsPerMinute,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                });
            });
        });

        services
            .AddMcpServer(options =>
            {
                options.ServerInfo = new() { Name = "allstats", Version = typeof(McpApp).Assembly.GetName().Version?.ToString(3) ?? "0.0.0" };
                options.ServerInstructions =
                    "Dados pessoais do Allstats (finanças, uso de IA, sites, saúde e treinos), somente leitura. " +
                    "Datas no formato yyyy-MM-dd; sem datas, as ferramentas usam os últimos 30 dias. " +
                    "Comece por allstats_status para saber o que existe e quando foi atualizado.";
            })
            .WithHttpTransport(options => options.Stateless = true)
            .WithTools<StatusTools>()
            .WithTools<FinanceTools>()
            .WithTools<AiTools>()
            .WithTools<SitesTools>()
            .WithTools<HealthTools>()
            .WithTools<StravaTools>();
    }

    private static void ConfigurePipeline(WebApplication app)
    {
        McpServerConfig config = app.Services.GetRequiredService<McpServerConfig>();
        if (config.TrustProxy)
        {
            var forwarded = new ForwardedHeadersOptions { ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto };
            // Behind the cloud load balancer, whose address is not known in advance. Only enabled by ALLSTATS_MCP_TRUST_PROXY.
            forwarded.KnownIPNetworks.Clear();
            forwarded.KnownProxies.Clear();
            forwarded.ForwardLimit = 1;
            app.UseForwardedHeaders(forwarded);
        }

        app.UseMiddleware<AccessLogMiddleware>();
        app.UseRateLimiter();
        app.MapGet(HealthPath, () => Results.Text("ok"));
        app.UseMiddleware<BearerAuthMiddleware>();
        app.MapMcp(McpPath);
        app.MapFallback(() => Results.NotFound());
    }

    /// <summary>The client address used by the rate limiter and the access log.</summary>
    internal static string ClientAddress(HttpContext context) =>
        context.Connection.RemoteIpAddress is { } address
            ? (address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address).ToString()
            : IPAddress.None.ToString();
}
