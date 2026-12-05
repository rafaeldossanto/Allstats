using Allstats.Mcp;

// `--healthcheck` is the container's HEALTHCHECK: the runtime image has no curl, so the app checks itself.
if (args is ["--healthcheck"])
{
    return await HealthCheck.RunAsync();
}

WebApplication app = McpApp.Build(args);
await app.RunAsync();
return 0;

/// <summary>Entry point; public so the integration tests can host it.</summary>
public partial class Program;
