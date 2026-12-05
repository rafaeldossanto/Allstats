namespace Allstats.Mcp;

/// <summary>The container health check: asks the local liveness endpoint and exits 0 when it answers.</summary>
public static class HealthCheck
{
    /// <summary>The address checked, inside the container.</summary>
    public const string Url = "http://127.0.0.1:8080" + McpApp.HealthPath;

    /// <summary>Runs the check.</summary>
    public static async Task<int> RunAsync()
    {
        try
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
            using HttpResponseMessage response = await client.GetAsync(new Uri(Url)).ConfigureAwait(false);
            return response.IsSuccessStatusCode ? 0 : 1;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return 1;
        }
    }
}
