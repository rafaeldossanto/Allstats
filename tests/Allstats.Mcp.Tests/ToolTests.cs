using System.Text.Json;
using Allstats.Data;
using Allstats.Data.Archive;
using Allstats.Data.Documents;
using Allstats.Mcp.Tests.Support;
using MongoDB.Driver;

namespace Allstats.Mcp.Tests;

public sealed class ToolTests(MongoFixture mongo)
{
    public static readonly string[] AllTools =
    [
        "allstats_overview", "allstats_status", "allstats_alerts", "allstats_agenda", "allstats_activity",
        "finance_overview", "finance_accounts", "finance_transactions", "finance_spending", "finance_cashflow", "finance_recurring",
        "finance_bills", "finance_investments", "finance_daily",
        "ai_overview", "ai_status", "ai_usage_daily", "ai_usage_summary",
        "sites_overview", "sites_analytics_daily", "sites_checks",
        "health_overview", "health_daily", "health_sleep", "health_summary", "health_types", "health_rollups", "health_intraday", "health_points",
        "strava_training", "strava_totals", "strava_athlete", "strava_activities", "strava_activity",
    ];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<(McpHost Host, HttpClient Client)> StartAsync()
    {
        McpHost host = await new McpHost(mongo).InitializedAsync();
        await Seed.AllAsync(host);
        return (host, host.StartServer());
    }

    [Fact]
    public async Task Initialize_names_the_server()
    {
        (McpHost host, HttpClient client) = await StartAsync();
        await using (host)
        {
            JsonElement result = await McpHost.SendAsync(client, "initialize", new
            {
                protocolVersion = "2025-06-18",
                capabilities = new { },
                clientInfo = new { name = "test", version = "0" },
            });

            Assert.Equal("allstats", result.GetProperty("serverInfo").GetProperty("name").GetString());
            Assert.True(result.GetProperty("capabilities").TryGetProperty("tools", out _));
        }
    }

    [Fact]
    public async Task Tools_list_has_every_tool()
    {
        (McpHost host, HttpClient client) = await StartAsync();
        await using (host)
        {
            JsonElement result = await McpHost.SendAsync(client, "tools/list");

            List<string> names = result.GetProperty("tools").EnumerateArray().Select(t => t.GetProperty("name").GetString()!).Order().ToList();
            Assert.Equal(AllTools.Order().ToList(), names);
        }
    }

    [Fact]
    public async Task Status_reports_sources_and_newest_days()
    {
        (McpHost host, HttpClient client) = await StartAsync();
        await using (host)
        {
            JsonElement status = await McpHost.CallAsync(client, "allstats_status");

            Assert.Equal("2026-03-20", status.GetProperty("today").GetString());
            JsonElement finance = status.GetProperty("sources").EnumerateArray().Single(s => s.GetProperty("source").GetString() == "finance");
            Assert.Equal("Ok", finance.GetProperty("last_run_status").GetString());
            JsonElement health = status.GetProperty("sources").EnumerateArray().Single(s => s.GetProperty("source").GetString() == "health");
            Assert.Equal("RateLimited", health.GetProperty("last_error_kind").GetString());
            Assert.Equal("2026-03-20", status.GetProperty("newest_days").GetProperty("finance_transactions").GetString());
            Assert.Equal("2026-03-19", status.GetProperty("newest_days").GetProperty("strava_activities").GetString());
        }
    }

    [Fact]
    public async Task Transactions_are_decrypted_filtered_and_capped()
    {
        (McpHost host, HttpClient client) = await StartAsync();
        await using (host)
        {
            JsonElement all = await McpHost.CallAsync(client, "finance_transactions");
            Assert.Equal(5, all.GetProperty("count").GetInt32());
            JsonElement first = all.GetProperty("items")[0];
            Assert.Equal("2026-03-20", first.GetProperty("date").GetString());
            Assert.Equal(Seed.Description, first.GetProperty("description").GetString());
            Assert.Equal(Seed.Merchant, first.GetProperty("merchant").GetString());
            Assert.Equal("out", first.GetProperty("direction").GetString());
            Assert.False(first.TryGetProperty("decrypt_error", out _));

            JsonElement oneAccount = await McpHost.CallAsync(client, "finance_transactions", new { account_id = "acc-2" });
            Assert.Equal(2, oneAccount.GetProperty("count").GetInt32());

            JsonElement capped = await McpHost.CallAsync(client, "finance_transactions", new { limit = 2 });
            Assert.Equal(2, capped.GetProperty("count").GetInt32());
            Assert.True(capped.GetProperty("truncated").GetBoolean());

            JsonElement narrow = await McpHost.CallAsync(client, "finance_transactions", new { from = "2026-03-19", to = "2026-03-19" });
            Assert.Equal(1, narrow.GetProperty("count").GetInt32());
        }
    }

    [Fact]
    public async Task A_value_that_does_not_decrypt_is_flagged_and_the_rest_still_comes()
    {
        (McpHost host, HttpClient client) = await StartAsync();
        await using (host)
        {
            await host.RawDatabase.GetCollection<FinanceTransactionDocument>(CollectionNames.FinanceTransactions).InsertOneAsync(
                new FinanceTransactionDocument { ProviderId = "tx-bad", AccountId = "acc-1", Date = "2026-03-20", Amount = 1m, DescriptionCipher = "v1:AAAA" },
                cancellationToken: Ct);

            JsonElement result = await McpHost.CallAsync(client, "finance_transactions", new { from = "2026-03-20", to = "2026-03-20" });

            JsonElement bad = result.GetProperty("items").EnumerateArray().Single(t => t.GetProperty("transaction_id").GetString() == "tx-bad");
            Assert.True(bad.GetProperty("decrypt_error").GetBoolean());
            Assert.False(bad.TryGetProperty("description", out _));
            JsonElement good = result.GetProperty("items").EnumerateArray().Single(t => t.GetProperty("transaction_id").GetString() == "tx-0");
            Assert.Equal(Seed.Description, good.GetProperty("description").GetString());
        }
    }

    [Theory]
    [InlineData("2026-01-01", "2027-03-01", "no máximo 400 dias")]
    [InlineData("2026-03-20", "2026-03-01", "anterior")]
    [InlineData("20/03/2026", null, "yyyy-MM-dd")]
    public async Task Bad_dates_become_a_tool_error(string from, string? to, string message)
    {
        (McpHost host, HttpClient client) = await StartAsync();
        await using (host)
        {
            (bool isError, string text) = await McpHost.CallRawAsync(client, "finance_transactions", new { from, to });

            Assert.True(isError);
            Assert.Contains(message, text);
        }
    }

    [Fact]
    public async Task Limits_outside_the_range_are_refused()
    {
        (McpHost host, HttpClient client) = await StartAsync();
        await using (host)
        {
            (bool isError, string text) = await McpHost.CallRawAsync(client, "finance_transactions", new { limit = 5000 });

            Assert.True(isError);
            Assert.Contains("limit", text);
        }
    }

    [Fact]
    public async Task Finance_tools_return_the_stored_figures()
    {
        (McpHost host, HttpClient client) = await StartAsync();
        await using (host)
        {
            JsonElement accounts = await McpHost.CallAsync(client, "finance_accounts");
            Assert.Equal(2, accounts.GetProperty("count").GetInt32());
            Assert.Contains(accounts.GetProperty("items").EnumerateArray(), a => a.GetProperty("kind").GetString() == "credit_card");

            JsonElement bills = await McpHost.CallAsync(client, "finance_bills");
            Assert.Equal("2026-03-25", bills.GetProperty("items")[0].GetProperty("due_date").GetString());

            JsonElement investments = await McpHost.CallAsync(client, "finance_investments");
            Assert.Equal(9000m, investments.GetProperty("items")[0].GetProperty("balance").GetDecimal());

            JsonElement daily = await McpHost.CallAsync(client, "finance_daily", new { from = "2026-03-19", to = "2026-03-20" });
            Assert.Equal(10180.25m, daily.GetProperty("items")[1].GetProperty("net_worth").GetDecimal());

            JsonElement overview = await McpHost.CallAsync(client, "finance_overview");
            Assert.Equal(JsonValueKind.Object, overview.ValueKind);
        }
    }

    [Fact]
    public async Task Ai_and_sites_tools_filter_by_provider_and_site()
    {
        (McpHost host, HttpClient client) = await StartAsync();
        await using (host)
        {
            JsonElement status = await McpHost.CallAsync(client, "ai_status");
            Assert.Equal(42, status.GetProperty("items")[0].GetProperty("five_hour_percent").GetDouble());

            JsonElement usage = await McpHost.CallAsync(client, "ai_usage_daily", new { provider = "claude" });
            Assert.Equal(1, usage.GetProperty("count").GetInt32());
            Assert.Equal(150, usage.GetProperty("items")[0].GetProperty("total_tokens").GetInt64());

            JsonElement analytics = await McpHost.CallAsync(client, "sites_analytics_daily", new { site = "exemplo" });
            Assert.Equal(1, analytics.GetProperty("count").GetInt32());

            JsonElement lastDay = await McpHost.CallAsync(client, "sites_checks");
            Assert.Equal(1, lastDay.GetProperty("count").GetInt32());
            JsonElement twoDays = await McpHost.CallAsync(client, "sites_checks", new { hours = 48 });
            Assert.Equal(2, twoDays.GetProperty("count").GetInt32());

            (bool isError, _) = await McpHost.CallRawAsync(client, "sites_checks", new { hours = 10_000 });
            Assert.True(isError);

            Assert.Equal(JsonValueKind.Object, (await McpHost.CallAsync(client, "sites_overview")).ValueKind);
        }
    }

    [Fact]
    public async Task Health_tools_read_the_archive_and_decrypt_points()
    {
        (McpHost host, HttpClient client) = await StartAsync();
        await using (host)
        {
            JsonElement types = await McpHost.CallAsync(client, "health_types");
            Assert.Equal("heart-rate", types.GetProperty("rollups")[0].GetString());
            Assert.Equal("sleep", types.GetProperty("points")[0].GetString());

            JsonElement daily = await McpHost.CallAsync(client, "health_daily");
            Assert.Equal(8000, daily.GetProperty("items")[0].GetProperty("steps").GetInt32());

            JsonElement rollups = await McpHost.CallAsync(client, "health_rollups", new { type = "heart-rate" });
            Assert.Equal(64.5, rollups.GetProperty("items")[0].GetProperty("values").GetProperty("beatsPerMinuteAvg").GetDouble());

            JsonElement intraday = await McpHost.CallAsync(client, "health_intraday", new { type = "heart-rate", date = "2026-03-20" });
            Assert.Equal(1, intraday.GetProperty("count").GetInt32());

            JsonElement points = await McpHost.CallAsync(client, "health_points", new { type = "sleep" });
            Assert.Equal(Seed.SleepPointMarker, points.GetProperty("items")[0].GetProperty("points")[0].GetProperty("note").GetString());

            (bool tooWide, string text) = await McpHost.CallRawAsync(client, "health_points", new { type = "sleep", from = "2026-01-01", to = "2026-03-20" });
            Assert.True(tooWide);
            Assert.Contains("31 dias", text);

            (bool badType, _) = await McpHost.CallRawAsync(client, "health_rollups", new { type = "heart rate; drop" });
            Assert.True(badType);

            Assert.Equal(JsonValueKind.Object, (await McpHost.CallAsync(client, "health_overview")).ValueKind);
        }
    }

    [Fact]
    public async Task Activity_lists_leave_the_raw_json_in_the_database()
    {
        await using McpHost host = await new McpHost(mongo).InitializedAsync();
        await Seed.AllAsync(host);
        var archive = host.Repo<ArchiveReader>();

        Page<StravaActivityDocument> page = await archive.StravaActivitiesAsync("2026-03-01", "2026-03-20", 10, TestContext.Current.CancellationToken);
        StravaActivityDocument? whole = await archive.StravaActivityAsync(9001, TestContext.Current.CancellationToken);

        StravaActivityDocument listed = page.Items.Single(a => a.ActivityId == 9001);
        Assert.True(listed.HasDetail);
        Assert.Equal(5000, listed.DistanceMeters);
        Assert.NotNull(listed.NameCipher);
        Assert.Null(listed.DetailCipher);
        Assert.Equal("", listed.SummaryCipher);
        Assert.NotNull(whole!.DetailCipher);
        Assert.NotEqual("", whole.SummaryCipher);
    }

    [Fact]
    public async Task Strava_tools_never_return_places()
    {
        (McpHost host, HttpClient client) = await StartAsync();
        await using (host)
        {
            JsonElement activities = await McpHost.CallAsync(client, "strava_activities");
            JsonElement run = activities.GetProperty("items")[0];
            Assert.Equal(Seed.ActivityName, run.GetProperty("name").GetString());
            Assert.Equal(5000, run.GetProperty("distance_meters").GetDouble());

            JsonElement detail = await McpHost.CallAsync(client, "strava_activity", new { activity_id = 9001 });
            string text = detail.GetRawText();
            Assert.DoesNotContain("latlng", text);
            Assert.DoesNotContain("polyline", text);
            Assert.DoesNotContain("\"athlete\"", text);
            Assert.DoesNotContain("Cidade Exemplo", text);
            Assert.DoesNotContain("Estado Exemplo", text);
            Assert.DoesNotContain("Pais Exemplo", text);
            Assert.DoesNotContain("latitude", text);
            Assert.DoesNotContain("location", text);
            Assert.Equal("Relógio Exemplo", detail.GetProperty("detail").GetProperty("device_name").GetString());
            Assert.Equal(3, detail.GetProperty("detail").GetProperty("resource_state").GetInt32());
            JsonElement segment = detail.GetProperty("detail").GetProperty("segment_efforts")[0].GetProperty("segment");
            Assert.Equal(800, segment.GetProperty("distance").GetDouble());
            Assert.False(segment.TryGetProperty("city", out _));
            Assert.False(segment.TryGetProperty("state", out _));
            Assert.False(segment.TryGetProperty("country", out _));
            JsonElement heartRate = detail.GetProperty("streams").EnumerateArray().Single();
            Assert.Equal("heartrate", heartRate.GetProperty("type").GetString());
            Assert.Equal(150, heartRate.GetProperty("mean").GetDouble());
            Assert.Equal(160, heartRate.GetProperty("max").GetDouble());

            JsonElement athlete = await McpHost.CallAsync(client, "strava_athlete");
            JsonElement profile = athlete.GetProperty("profile");
            Assert.Equal("Tênis Exemplo", profile.GetProperty("shoes")[0].GetProperty("name").GetString());
            Assert.Equal("Ana", profile.GetProperty("firstname").GetString());
            Assert.Equal(3, profile.GetProperty("resource_state").GetInt32());
            Assert.False(profile.TryGetProperty("city", out _));
            Assert.False(profile.TryGetProperty("state", out _));
            Assert.False(profile.TryGetProperty("country", out _));
            Assert.DoesNotContain("Cidade Exemplo", athlete.GetRawText());
            Assert.Equal(10, athlete.GetProperty("stats").GetProperty("all_run_totals").GetProperty("count").GetInt32());

            (bool missing, string message) = await McpHost.CallRawAsync(client, "strava_activity", new { activity_id = 1 });
            Assert.True(missing);
            Assert.Contains("não encontrada", message);
        }
    }

    [Fact]
    public async Task The_server_never_writes_to_the_database()
    {
        (McpHost host, HttpClient client) = await StartAsync();
        await using (host)
        {
            List<string> before = await CollectionsAsync(host);
            long transactionsBefore = await host.RawDatabase.GetCollection<FinanceTransactionDocument>(CollectionNames.FinanceTransactions)
                .CountDocumentsAsync(FilterDefinition<FinanceTransactionDocument>.Empty, cancellationToken: Ct);

            foreach (string tool in AllTools.Where(t => t is not ("health_rollups" or "health_intraday" or "health_points" or "strava_activity")))
            {
                await McpHost.CallRawAsync(client, tool);
            }

            Assert.Equal(before, await CollectionsAsync(host));
            Assert.Equal(transactionsBefore, await host.RawDatabase.GetCollection<FinanceTransactionDocument>(CollectionNames.FinanceTransactions)
                .CountDocumentsAsync(FilterDefinition<FinanceTransactionDocument>.Empty, cancellationToken: Ct));
        }
    }

    private static async Task<List<string>> CollectionsAsync(McpHost host)
    {
        List<string> names = await (await host.RawDatabase.ListCollectionNamesAsync(cancellationToken: Ct)).ToListAsync(Ct);
        names.Sort(StringComparer.Ordinal);
        return names;
    }
}
