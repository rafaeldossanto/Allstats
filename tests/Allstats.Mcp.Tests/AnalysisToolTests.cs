using System.Text.Json;
using Allstats.Mcp.Tests.Support;

namespace Allstats.Mcp.Tests;

/// <summary>The tools that add up, compare and look across areas, over <see cref="Seed.AllAsync"/> plus <see cref="Seed.ExtrasAsync"/>.</summary>
public sealed class AnalysisToolTests(MongoFixture mongo)
{
    private async Task<(McpHost Host, HttpClient Client)> StartAsync()
    {
        McpHost host = await new McpHost(mongo).InitializedAsync();
        await Seed.AllAsync(host);
        await Seed.ExtrasAsync(host);
        return (host, host.StartServer());
    }

    private static IEnumerable<JsonElement> Items(JsonElement result, string name = "items") => result.GetProperty(name).EnumerateArray();

    [Fact]
    public async Task Overview_brings_every_area_alerts_and_the_next_days()
    {
        (McpHost host, HttpClient client) = await StartAsync();
        await using (host)
        {
            JsonElement overview = await McpHost.CallAsync(client, "allstats_overview");

            Assert.Equal("2026-03-20", overview.GetProperty("today").GetString());
            JsonElement finance = overview.GetProperty("finance");
            Assert.Equal(1500.25m, finance.GetProperty("total_balance").GetDecimal());
            Assert.Equal(249.90m, finance.GetProperty("month_spending").GetDecimal());
            Assert.Equal(239.90m, finance.GetProperty("month_spending_previous").GetDecimal());
            Assert.Equal("2026-03-25", finance.GetProperty("next_bill").GetProperty("due_date").GetString());
            Assert.Equal(165, overview.GetProperty("ai").GetProperty("tokens_today").GetInt64());
            JsonElement steps = Items(overview.GetProperty("health"), "metrics").Single(m => m.GetProperty("metric").GetString() == "steps");
            Assert.Equal(8000, steps.GetProperty("value").GetDouble());
            Assert.Equal(180, overview.GetProperty("health").GetProperty("sleep_debt_minutes").GetInt32());
            Assert.Equal(3, overview.GetProperty("training").GetProperty("activity_count").GetInt32());
            Assert.Contains(Items(overview, "alerts"), a => a.GetProperty("kind").GetString() == "ai_limit");
            Assert.Equal(["ai_weekly_reset", "bill"], Items(overview, "next_days").Select(i => i.GetProperty("kind").GetString()));
        }
    }

    [Fact]
    public async Task Alerts_come_most_urgent_first_with_their_explanation()
    {
        (McpHost host, HttpClient client) = await StartAsync();
        await using (host)
        {
            JsonElement result = await McpHost.CallAsync(client, "allstats_alerts");

            List<JsonElement> alerts = Items(result, "alerts").ToList();
            Assert.Equal(3, result.GetProperty("count").GetInt32());
            Assert.Equal("google_sign_in", alerts[0].GetProperty("kind").GetString());
            Assert.Equal("critical", alerts[0].GetProperty("severity").GetString());
            Assert.Contains(alerts, a => a.GetProperty("key").GetString() == "ai:claude:week");
            Assert.Contains(alerts, a => a.GetProperty("key").GetString() == "stale:health.strava");
            Assert.All(alerts, a => Assert.StartsWith("Por que o aviso", a.GetProperty("explanation").GetString()));
            Assert.Equal(90, result.GetProperty("thresholds").GetProperty("ai_limit_percent").GetDouble());
        }
    }

    [Fact]
    public async Task Status_tells_the_state_and_whether_a_source_is_late()
    {
        (McpHost host, HttpClient client) = await StartAsync();
        await using (host)
        {
            JsonElement status = await McpHost.CallAsync(client, "allstats_status");

            JsonElement[] sources = Items(status, "sources").ToArray();
            JsonElement strava = sources.Single(s => s.GetProperty("source").GetString() == "health.strava");
            Assert.True(strava.GetProperty("late").GetBoolean());
            Assert.Equal(60, strava.GetProperty("interval_minutes").GetInt32());
            JsonElement health = sources.Single(s => s.GetProperty("source").GetString() == "health");
            Assert.Equal("error", health.GetProperty("state").GetString());
            Assert.Equal(2, health.GetProperty("consecutive_failures").GetInt32());
            JsonElement finance = sources.Single(s => s.GetProperty("source").GetString() == "finance");
            Assert.False(finance.GetProperty("late").GetBoolean());
            Assert.Equal("UTC", status.GetProperty("time_zone").GetString());
        }
    }

    [Fact]
    public async Task Agenda_looks_as_far_as_asked()
    {
        (McpHost host, HttpClient client) = await StartAsync();
        await using (host)
        {
            JsonElement month = await McpHost.CallAsync(client, "allstats_agenda");
            Assert.Equal(2, month.GetProperty("count").GetInt32());
            JsonElement bill = Items(month).Single(i => i.GetProperty("kind").GetString() == "bill");
            Assert.Equal(320m, bill.GetProperty("amount").GetDecimal());

            JsonElement threeDays = await McpHost.CallAsync(client, "allstats_agenda", new { days = 3 });
            Assert.Equal("ai_weekly_reset", Items(threeDays).Single().GetProperty("kind").GetString());

            (bool isError, _) = await McpHost.CallRawAsync(client, "allstats_agenda", new { days = 400 });
            Assert.True(isError);
        }
    }

    [Fact]
    public async Task Activity_has_the_calendar_and_its_highlights()
    {
        (McpHost host, HttpClient client) = await StartAsync();
        await using (host)
        {
            JsonElement both = await McpHost.CallAsync(client, "allstats_activity");

            JsonElement tokens = both.GetProperty("tokens");
            Assert.Equal(265m, tokens.GetProperty("total").GetDecimal());
            Assert.Equal(2, tokens.GetProperty("highlights").GetProperty("active_days").GetInt32());
            Assert.Equal("2026-03-20", tokens.GetProperty("highlights").GetProperty("best_day").GetString());
            JsonElement spending = both.GetProperty("spending");
            Assert.Equal(569.60m, spending.GetProperty("total").GetDecimal());
            Assert.Equal(6, spending.GetProperty("highlights").GetProperty("current_streak").GetInt32());
            Assert.All(Items(spending, "days"), d => Assert.True(d.GetProperty("value").GetDecimal() > 0));

            JsonElement onlyTokens = await McpHost.CallAsync(client, "allstats_activity", new { metric = "tokens" });
            Assert.False(onlyTokens.TryGetProperty("spending", out _));
        }
    }

    [Fact]
    public async Task Transactions_can_be_searched_and_filtered_with_totals()
    {
        (McpHost host, HttpClient client) = await StartAsync();
        await using (host)
        {
            JsonElement all = await McpHost.CallAsync(client, "finance_transactions");
            Assert.Equal(11, all.GetProperty("matched").GetInt32());
            Assert.Equal(249.90m, all.GetProperty("total_spending").GetDecimal());

            JsonElement spending = await McpHost.CallAsync(client, "finance_transactions", new { spending_only = true });
            Assert.Equal(7, spending.GetProperty("matched").GetInt32());
            Assert.All(Items(spending), t => Assert.True(t.GetProperty("counts_as_spending").GetBoolean()));

            JsonElement bakery = await McpHost.CallAsync(client, "finance_transactions", new { query = "PADARIA" });
            Assert.Equal(5, bakery.GetProperty("matched").GetInt32());
            Assert.Equal(60m, bakery.GetProperty("total_out").GetDecimal());

            JsonElement accents = await McpHost.CallAsync(client, "finance_transactions", new { query = "paes" });
            Assert.Equal(5, accents.GetProperty("matched").GetInt32());

            JsonElement income = await McpHost.CallAsync(client, "finance_transactions", new { direction = "in" });
            Assert.Equal(5020m, income.GetProperty("total_in").GetDecimal());

            JsonElement salary = await McpHost.CallAsync(client, "finance_transactions", new { category = "salário" });
            JsonElement paid = Items(salary).Single();
            Assert.Equal("Salary", paid.GetProperty("category").GetString());
            Assert.Equal("Salário", paid.GetProperty("category_label").GetString());
            Assert.Equal("Banco Exemplo · Conta corrente", paid.GetProperty("account").GetString());

            JsonElement range = await McpHost.CallAsync(client, "finance_transactions", new { min_amount = 100, max_amount = 400 });
            Assert.Equal(["tx-market-2", "tx-billpay"], Items(range).Select(t => t.GetProperty("transaction_id").GetString()));
            Assert.False(Items(range).Last().GetProperty("counts_as_spending").GetBoolean());

            JsonElement capped = await McpHost.CallAsync(client, "finance_transactions", new { limit = 2 });
            Assert.True(capped.GetProperty("truncated").GetBoolean());
            Assert.Equal(11, capped.GetProperty("matched").GetInt32());

            (bool both, string text) = await McpHost.CallRawAsync(client, "finance_transactions", new { month = "2026-03", from = "2026-03-01" });
            Assert.True(both);
            Assert.Contains("month", text);
        }
    }

    [Fact]
    public async Task Spending_groups_by_category_and_compares_with_the_same_days_of_last_month()
    {
        (McpHost host, HttpClient client) = await StartAsync();
        await using (host)
        {
            JsonElement result = await McpHost.CallAsync(client, "finance_spending", new { month = "2026-03" });

            Assert.Equal("2026-03-01", result.GetProperty("from").GetString());
            Assert.Equal("2026-03-20", result.GetProperty("to").GetString());
            Assert.Equal(249.90m, result.GetProperty("total").GetDecimal());
            Assert.Equal("2026-02-20", result.GetProperty("previous").GetProperty("to").GetString());
            Assert.Equal(239.90m, result.GetProperty("previous").GetProperty("total").GetDecimal());
            Assert.Equal(4.2, result.GetProperty("change_percent").GetDouble());

            JsonElement groceries = Items(result, "groups").First();
            Assert.Equal("Groceries", groceries.GetProperty("key").GetString());
            Assert.Equal("Mercado", groceries.GetProperty("label").GetString());
            Assert.Equal(200m, groceries.GetProperty("previous_total").GetDecimal());
            Assert.Equal(-25.0, groceries.GetProperty("change_percent").GetDouble());
            JsonElement streaming = Items(result, "groups").Single(g => g.GetProperty("key").GetString() == "Video streaming");
            Assert.Equal("Streaming de vídeo", streaming.GetProperty("label").GetString());
        }
    }

    [Fact]
    public async Task Spending_groups_by_payee_and_by_month()
    {
        (McpHost host, HttpClient client) = await StartAsync();
        await using (host)
        {
            JsonElement payees = await McpHost.CallAsync(client, "finance_spending", new { month = "2026-03", group_by = "merchant" });
            Assert.Equal(["mercado exemplo", "ana paes ltda", "streaming exemplo"], Items(payees, "groups").Select(g => g.GetProperty("key").GetString()));
            Assert.Equal(Seed.Merchant, Items(payees, "groups").ElementAt(1).GetProperty("label").GetString());

            JsonElement months = await McpHost.CallAsync(client, "finance_spending", new { from = "2025-12-01", to = "2026-03-20", group_by = "month", compare = false });
            Assert.Equal(["2025-12", "2026-01", "2026-02", "2026-03"], Items(months, "groups").Select(g => g.GetProperty("key").GetString()));
            Assert.Equal(239.90m, Items(months, "groups").ElementAt(2).GetProperty("total").GetDecimal());
            Assert.False(months.TryGetProperty("previous", out _));

            JsonElement streaming = await McpHost.CallAsync(client, "finance_spending", new { from = "2025-12-01", to = "2026-03-20", group_by = "month", query = "streaming", compare = false });
            Assert.Equal(4, streaming.GetProperty("count").GetInt32());
            Assert.All(Items(streaming, "groups"), g => Assert.Equal(Seed.StreamingPrice, g.GetProperty("total").GetDecimal()));

            (bool isError, string text) = await McpHost.CallRawAsync(client, "finance_spending", new { group_by = "planeta" });
            Assert.True(isError);
            Assert.Contains("category", text);
        }
    }

    [Fact]
    public async Task Cashflow_shows_money_in_spending_and_what_was_left_per_month()
    {
        (McpHost host, HttpClient client) = await StartAsync();
        await using (host)
        {
            JsonElement result = await McpHost.CallAsync(client, "finance_cashflow", new { months = 4 });

            List<JsonElement> months = Items(result, "months").ToList();
            Assert.Equal(["2025-12", "2026-01", "2026-02", "2026-03"], months.Select(m => m.GetProperty("month").GetString()));
            JsonElement march = months[3];
            Assert.Equal(5000m, march.GetProperty("income").GetDecimal());
            Assert.Equal(249.90m, march.GetProperty("spending").GetDecimal());
            Assert.Equal(4750.10m, march.GetProperty("net").GetDecimal());
            Assert.Equal(95.0, march.GetProperty("savings_rate_percent").GetDouble());
            Assert.Equal(10180.25m, march.GetProperty("net_worth_end").GetDecimal());
            Assert.Equal(569.60m, result.GetProperty("total_spending").GetDecimal());

            (bool isError, _) = await McpHost.CallRawAsync(client, "finance_cashflow", new { to_month = "2027-01" });
            Assert.True(isError);
        }
    }

    [Fact]
    public async Task Recurring_finds_the_subscription()
    {
        (McpHost host, HttpClient client) = await StartAsync();
        await using (host)
        {
            JsonElement result = await McpHost.CallAsync(client, "finance_recurring");

            JsonElement streaming = Items(result).Single();
            Assert.StartsWith(Seed.Streaming, streaming.GetProperty("label").GetString());
            Assert.Equal("monthly", streaming.GetProperty("cadence").GetString());
            Assert.Equal(4, streaming.GetProperty("months_seen").GetInt32());
            Assert.True(streaming.GetProperty("likely_subscription").GetBoolean());
            Assert.True(streaming.GetProperty("active").GetBoolean());
            Assert.Equal("2026-04-05", streaming.GetProperty("next_expected_day").GetString());
            Assert.Equal("Streaming de vídeo", streaming.GetProperty("category_label").GetString());
            Assert.Equal(Seed.StreamingPrice, result.GetProperty("subscriptions_monthly_total").GetDecimal());

            JsonElement twoMonths = await McpHost.CallAsync(client, "finance_recurring", new { min_months = 2 });
            Assert.Equal(2, twoMonths.GetProperty("count").GetInt32());
            JsonElement market = Items(twoMonths).Single(r => r.GetProperty("label").GetString() == "Mercado Exemplo");
            Assert.False(market.GetProperty("amount_stable").GetBoolean());
            Assert.False(market.GetProperty("likely_subscription").GetBoolean());

            (bool isError, _) = await McpHost.CallRawAsync(client, "finance_recurring", new { months = 3, min_months = 5 });
            Assert.True(isError);
        }
    }

    [Fact]
    public async Task Ai_overview_and_summary_add_up_tokens()
    {
        (McpHost host, HttpClient client) = await StartAsync();
        await using (host)
        {
            JsonElement overview = await McpHost.CallAsync(client, "ai_overview");
            Assert.Equal(165, overview.GetProperty("total").GetProperty("tokens_today").GetInt64());
            JsonElement claude = Items(overview, "providers").Single(p => p.GetProperty("provider").GetString() == "claude");
            Assert.Equal(95, claude.GetProperty("weekly_percent").GetDouble());

            JsonElement summary = await McpHost.CallAsync(client, "ai_usage_summary");
            Assert.Equal(165, summary.GetProperty("total_tokens").GetInt64());
            Assert.Equal(100, summary.GetProperty("previous_total_tokens").GetInt64());
            Assert.Equal(65.0, summary.GetProperty("change_percent").GetDouble());
            Assert.Equal("2026-03-20", summary.GetProperty("busiest_day").GetString());
            JsonElement first = Items(summary, "groups").First();
            Assert.Equal("claude", first.GetProperty("key").GetString());
            Assert.Equal(90.9, first.GetProperty("share_percent").GetDouble());

            JsonElement weekdays = await McpHost.CallAsync(client, "ai_usage_summary", new { group_by = "weekday" });
            Assert.Equal("sexta", Items(weekdays, "groups").Single().GetProperty("label").GetString());
        }
    }

    [Fact]
    public async Task Sleep_has_each_night_the_averages_and_the_debt()
    {
        (McpHost host, HttpClient client) = await StartAsync();
        await using (host)
        {
            JsonElement result = await McpHost.CallAsync(client, "health_sleep");

            Assert.Equal(480, result.GetProperty("goal_minutes").GetInt32());
            Assert.Equal(["2026-03-18", "2026-03-19", "2026-03-20"], Items(result, "nights").Select(n => n.GetProperty("day").GetString()));
            JsonElement first = Items(result, "nights").First();
            Assert.Equal("23:30", first.GetProperty("bedtime").GetString());
            Assert.Equal(98.0, first.GetProperty("efficiency_percent").GetDouble());
            JsonElement summary = result.GetProperty("summary");
            Assert.Equal(180, summary.GetProperty("debt_minutes").GetInt32());
            Assert.Equal(2, summary.GetProperty("nights_below_goal").GetInt32());
            Assert.Equal(427, summary.GetProperty("average_minutes").GetDouble());
            Assert.Equal("00:00", summary.GetProperty("average_bedtime").GetString());
            Assert.Equal("07:35", summary.GetProperty("average_wake_time").GetString());
            Assert.Equal("2026-03-19", summary.GetProperty("shortest_night").GetString());
            Assert.Equal(180, result.GetProperty("last_seven_nights").GetProperty("debt_minutes").GetInt32());
        }
    }

    [Fact]
    public async Task Health_summary_compares_each_metric_with_the_period_before()
    {
        (McpHost host, HttpClient client) = await StartAsync();
        await using (host)
        {
            JsonElement result = await McpHost.CallAsync(client, "health_summary");

            JsonElement steps = Items(result, "metrics").Single(m => m.GetProperty("metric").GetString() == "steps");
            Assert.Equal(3, steps.GetProperty("days_with_data").GetInt32());
            Assert.Equal(8000, steps.GetProperty("average").GetDouble());
            Assert.Equal(6000, steps.GetProperty("min").GetDouble());
            Assert.Equal("2026-03-19", steps.GetProperty("min_day").GetString());
            Assert.Equal(24000, steps.GetProperty("total").GetDouble());
            Assert.Equal(4000, steps.GetProperty("previous_average").GetDouble());
            Assert.Equal(100.0, steps.GetProperty("change_percent").GetDouble());
            JsonElement weight = Items(result, "metrics").Single(m => m.GetProperty("metric").GetString() == "weight");
            Assert.Equal(0, weight.GetProperty("days_with_data").GetInt32());
            Assert.False(weight.TryGetProperty("average", out _));
        }
    }

    [Fact]
    public async Task Strava_totals_group_by_sport_and_training_matches_the_app()
    {
        (McpHost host, HttpClient client) = await StartAsync();
        await using (host)
        {
            JsonElement totals = await McpHost.CallAsync(client, "strava_totals");
            Assert.Equal(["ride", "run"], Items(totals, "groups").Select(g => g.GetProperty("key").GetString()));
            JsonElement run = Items(totals, "groups").Last();
            Assert.Equal(5, run.GetProperty("distance_km").GetDouble());
            Assert.Equal(5.0, run.GetProperty("pace_min_per_km").GetDouble());
            Assert.Equal(150, run.GetProperty("average_heart_rate").GetDouble());
            Assert.Equal(2, totals.GetProperty("total").GetProperty("activities").GetInt32());
            Assert.Equal(1, totals.GetProperty("previous").GetProperty("activities").GetInt32());

            JsonElement onlyRuns = await McpHost.CallAsync(client, "strava_totals", new { sport = "run" });
            Assert.Equal(1, onlyRuns.GetProperty("total").GetProperty("activities").GetInt32());

            JsonElement weeks = await McpHost.CallAsync(client, "strava_totals", new { group_by = "week" });
            Assert.Equal(["2026-03-09", "2026-03-16"], Items(weeks, "groups").Select(g => g.GetProperty("key").GetString()));

            JsonElement training = await McpHost.CallAsync(client, "strava_training");
            Assert.Equal(3, training.GetProperty("activity_count").GetInt32());
            Assert.Equal(9001, Items(training, "recent").First().GetProperty("id").GetInt64());
            Assert.DoesNotContain("polyline", training.GetRawText());
        }
    }

    [Fact]
    public async Task Prompts_lead_to_the_tools()
    {
        (McpHost host, HttpClient client) = await StartAsync();
        await using (host)
        {
            JsonElement list = await McpHost.SendAsync(client, "prompts/list");
            Assert.Equal(
                ["checkup_de_saude", "resumo_do_dia", "revisao_financeira", "revisao_semanal", "uso_de_ia"],
                Items(list, "prompts").Select(p => p.GetProperty("name").GetString()).Order());

            JsonElement today = await McpHost.SendAsync(client, "prompts/get", new { name = "resumo_do_dia" });
            Assert.Contains("allstats_overview", Items(today, "messages").Single().GetProperty("content").GetProperty("text").GetString());

            JsonElement month = await McpHost.SendAsync(client, "prompts/get", new { name = "revisao_financeira", arguments = new { month = "2026-02" } });
            Assert.Contains("month 2026-02", Items(month, "messages").Single().GetProperty("content").GetProperty("text").GetString());

            JsonElement bad = await McpHost.SendAsync(client, "prompts/get", new { name = "revisao_financeira", arguments = new { month = "fevereiro" } });
            Assert.Contains("yyyy-MM", bad.GetProperty("message").GetString());
        }
    }

    [Fact]
    public async Task The_guide_is_a_resource_with_the_category_table()
    {
        (McpHost host, HttpClient client) = await StartAsync();
        await using (host)
        {
            JsonElement list = await McpHost.SendAsync(client, "resources/list");
            JsonElement guide = Items(list, "resources").Single();
            Assert.Equal("allstats://guia", guide.GetProperty("uri").GetString());
            Assert.Equal("text/markdown", guide.GetProperty("mimeType").GetString());

            JsonElement read = await McpHost.SendAsync(client, "resources/read", new { uri = "allstats://guia" });
            string text = Items(read, "contents").Single().GetProperty("text").GetString()!;
            Assert.StartsWith("# Guia dos dados do Allstats", text);
            Assert.Contains("| video streaming | Streaming de vídeo |", text);
        }
    }

    [Fact]
    public async Task Initialize_announces_tools_prompts_resources_and_instructions()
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

            JsonElement capabilities = result.GetProperty("capabilities");
            Assert.True(capabilities.TryGetProperty("tools", out _));
            Assert.True(capabilities.TryGetProperty("prompts", out _));
            Assert.True(capabilities.TryGetProperty("resources", out _));
            Assert.Contains("allstats_overview", result.GetProperty("instructions").GetString());
        }
    }

    [Fact]
    public async Task Strava_activity_gives_whole_streams_and_the_summary_before_the_detail()
    {
        (McpHost host, HttpClient client) = await StartAsync();
        await using (host)
        {
            JsonElement full = await McpHost.CallAsync(client, "strava_activity", new { activity_id = 9001, samples = 5000 });
            JsonElement heartRate = Items(full, "streams").Single();
            Assert.Equal([140d, 150d, 160d], heartRate.GetProperty("series").EnumerateArray().Select(v => v.GetDouble()));
            Assert.False(full.TryGetProperty("truncated", out _));

            JsonElement pending = await McpHost.CallAsync(client, "strava_activity", new { activity_id = 9002 });
            Assert.Equal(10, pending.GetProperty("detail").GetProperty("workout_type").GetInt32());
            Assert.DoesNotContain("latlng", pending.GetRawText());

            (bool error, string message) = await McpHost.CallRawAsync(client, "strava_activity", new { activity_id = 9001, samples = 5 });
            Assert.True(error);
            Assert.Contains("samples", message);
        }
    }
}
