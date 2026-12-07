using System.Net;
using System.Threading.RateLimiting;
using Allstats.Core;
using Allstats.Core.Config;
using Allstats.Data;
using Allstats.Mcp.Guide;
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

    /// <summary>What the server tells the assistant when it connects.</summary>
    public const string Instructions =
        "Dados pessoais do Allstats, somente leitura: finanças (Pluggy), uso de IA, sites, saúde (Google Health) e treinos (Strava) de uma pessoa. " +
        "Para perguntas gerais comece por allstats_overview; para saber se os dados estão em dia, allstats_status; avisos em allstats_alerts e o que vem em allstats_agenda. " +
        "Para somar ou comparar, prefira as ferramentas que agregam (finance_spending, finance_cashflow, finance_recurring, ai_usage_summary, health_summary, health_sleep, strava_totals) " +
        "a puxar listas e somar. Dias no formato yyyy-MM-dd, no fuso local; instantes em UTC; sem datas, os últimos 30 dias; várias ferramentas aceitam month (yyyy-MM). " +
        "Valores em dinheiro na moeda da conta (normalmente BRL), positivos, com a direção in ou out. Gasto é a regra do app: sem pagamento de fatura e sem transferência entre contas próprias. " +
        "Listas com truncated: true foram cortadas: estreite as datas ou use filtros. O recurso allstats://guia explica cada área, as unidades e as regras.";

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
        services.AddSingleton<SourceStatusReader>();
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
                options.ServerInstructions = Instructions;
            })
            .WithHttpTransport(options => options.Stateless = true)
            .WithTools<OverviewTools>()
            .WithTools<StatusTools>()
            .WithTools<FinanceTools>()
            .WithTools<AiTools>()
            .WithTools<SitesTools>()
            .WithTools<HealthTools>()
            .WithTools<StravaTools>()
            .WithPrompts<Prompts>()
            .WithResources<GuideResource>();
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
