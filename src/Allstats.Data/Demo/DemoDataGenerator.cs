using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Allstats.Core.Collection;
using Allstats.Core.Config;
using Allstats.Data.Documents;
using Allstats.Data.Repositories;

namespace Allstats.Data.Demo;

/// <summary>Everything the demonstration database holds, in memory. All names, sites and values are invented.</summary>
public sealed record DemoDataSet
{
    /// <summary>Accounts.</summary>
    public IReadOnlyList<FinanceAccountDocument> Accounts { get; init; } = [];

    /// <summary>Transactions with plain text (the repository encrypts them).</summary>
    public IReadOnlyList<FinanceTransactionData> Transactions { get; init; } = [];

    /// <summary>Card bills.</summary>
    public IReadOnlyList<FinanceBillDocument> Bills { get; init; } = [];

    /// <summary>Investments.</summary>
    public IReadOnlyList<FinanceInvestmentDocument> Investments { get; init; } = [];

    /// <summary>Daily snapshots.</summary>
    public IReadOnlyList<FinanceDailyDocument> FinanceDaily { get; init; } = [];

    /// <summary>Daily AI tokens.</summary>
    public IReadOnlyList<AiDailyDocument> AiDaily { get; init; } = [];

    /// <summary>AI limits and subscriptions.</summary>
    public IReadOnlyList<AiStatusDocument> AiStatus { get; init; } = [];

    /// <summary>Daily site analytics.</summary>
    public IReadOnlyList<SitesDailyDocument> SitesDaily { get; init; } = [];

    /// <summary>Availability checks.</summary>
    public IReadOnlyList<SiteCheckDocument> SiteChecks { get; init; } = [];

    /// <summary>Daily health metrics.</summary>
    public IReadOnlyList<HealthDailyDocument> HealthDaily { get; init; } = [];

    /// <summary>Collector runs, so every card shows a last-update time.</summary>
    public IReadOnlyList<SyncRun> SyncRuns { get; init; } = [];

    /// <summary>Strava activities of the last <see cref="DemoDataGenerator.TrainingDays"/> days, as the list endpoint gives them.</summary>
    public IReadOnlyList<StravaActivityData> StravaActivities { get; init; } = [];

    /// <summary>The detail of each activity.</summary>
    public IReadOnlyList<StravaActivityDetailData> StravaDetails { get; init; } = [];

    /// <summary>The Strava athlete (invented name and gear).</summary>
    public StravaAthleteData? StravaAthlete { get; init; }
}

/// <summary>
/// Builds 90 days of synthetic data, deterministically: a value depends only on a fixed seed and the day, never on
/// when the generator runs, so regenerating on a later day yields the same past days. Pure: no I/O.
/// </summary>
public static class DemoDataGenerator
{
    /// <summary>How many days of history are generated.</summary>
    public const int Days = 90;

    /// <summary>How many days of Strava activities are generated (a year, for the year totals and the records).</summary>
    public const int TrainingDays = 365;

    // Only a fixed value for repeatable data. It keeps the text from when the app was called Cockpit: changing it would
    // change every generated record (and the screenshots made from them).
    private const string Seed = "cockpit-demo-v1";
    private const string CheckingId = "demo-account-checking";
    private const string SavingsId = "demo-account-savings";
    private const string CardId = "demo-account-card";
    private const decimal CardLimit = 12000m;
    private static readonly string[] Providers = ["claude", "codex", "gemini"];

    private sealed record Spend(string Merchant, string Description, string Category, decimal Min, decimal Max);

    private static readonly Spend[] DailySpends =
    [
        new("Mercado Exemplo", "COMPRA MERCADO EXEMPLO", "Groceries", 35m, 260m),
        new("Padaria Exemplo", "PADARIA EXEMPLO", "Groceries", 8m, 45m),
        new("Restaurante Exemplo", "RESTAURANTE EXEMPLO", "Eating out", 40m, 140m),
        new("Posto Exemplo", "POSTO EXEMPLO", "Gas stations", 90m, 260m),
        new("Transporte Exemplo", "APP TRANSPORTE EXEMPLO", "Taxi and ride-hailing", 14m, 48m),
        new("Farmácia Exemplo", "FARMACIA EXEMPLO", "Pharmacy", 22m, 180m),
        new("Cinema Exemplo", "CINEMA EXEMPLO", "Entertainment", 30m, 90m),
        new("Livraria Exemplo", "LIVRARIA EXEMPLO", "Bookstore", 35m, 150m),
    ];

    /// <summary>Generates the data set for the 90 days ending today (local day of <paramref name="time"/>).</summary>
    public static DemoDataSet Generate(TimeProvider time)
    {
        DateTimeOffset now = time.GetUtcNow();
        string today = DayKey.Today(time);
        IReadOnlyList<string> days = DayKey.Range(DayKey.AddDays(today, -(Days - 1)), today);

        (List<FinanceTransactionData> transactions, List<FinanceDailyDocument> daily, decimal card, decimal checking, decimal savings, decimal invested) = Finance(days, today);
        List<FinanceBillDocument> bills = Bills(transactions, today);
        DemoDataSet finance = new()
        {
            Accounts =
            [
                Account(CheckingId, "Conta Corrente", FinanceAccountKind.Checking, checking, null, null, now),
                Account(SavingsId, "Poupança", FinanceAccountKind.Savings, savings, null, null, now),
                Account(CardId, "Cartão Exemplo", FinanceAccountKind.CreditCard, card, CardLimit, CardLimit - card, now),
            ],
            Transactions = transactions,
            Bills = bills,
            Investments =
            [
                new FinanceInvestmentDocument { ProviderId = "demo-investment-treasury", ItemId = "demo-item-1", Name = "Tesouro Exemplo", Type = "FIXED_INCOME", Balance = Math.Round(invested * 0.6m, 2) },
                new FinanceInvestmentDocument { ProviderId = "demo-investment-cdb", ItemId = "demo-item-1", Name = "CDB Exemplo", Type = "FIXED_INCOME", Balance = Math.Round(invested * 0.4m, 2) },
            ],
            FinanceDaily = daily,
        };

        List<AiDailyDocument> aiDaily = AiDaily(days);
        (List<StravaActivityData> activities, List<StravaActivityDetailData> details) = Training(DayKey.Range(DayKey.AddDays(today, -(TrainingDays - 1)), today), time);
        return finance with
        {
            StravaActivities = activities,
            StravaDetails = details,
            StravaAthlete = Athlete(activities, now),
            AiDaily = aiDaily,
            AiStatus = AiStatus(aiDaily, today, now),
            SitesDaily = SitesDaily(days),
            SiteChecks = SiteChecks(now, today, time),
            HealthDaily = Health(days, time),
            SyncRuns = SourceIds.All.SelectMany(source => Enumerable.Range(0, 5).Select(i =>
            {
                DateTimeOffset started = now.AddMinutes(-(i * 7 + 2));
                return new SyncRun(source, started, started.AddSeconds(3), SyncRunStatus.Ok, null, null, 10 + i);
            })).ToList(),
        };
    }

    /// <summary>A number in [0, 1) that depends only on the seed and the key.</summary>
    internal static double Unit(string key)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(Seed + "|" + key));
        return (BitConverter.ToUInt64(hash, 0) >> 11) / (double)(1UL << 53);
    }

    private static decimal Between(string key, decimal min, decimal max) =>
        Math.Round(min + ((max - min) * (decimal)Unit(key)), 2);

    private static FinanceAccountDocument Account(string id, string name, FinanceAccountKind kind, decimal balance, decimal? limit, decimal? available, DateTimeOffset now) => new()
    {
        ProviderId = id,
        ItemId = "demo-item-1",
        Institution = "Banco Exemplo",
        Name = name,
        Kind = kind,
        Currency = "BRL",
        Balance = balance,
        CreditLimit = limit,
        AvailableCredit = available,
        UpdatedAt = now,
    };

    private static (List<FinanceTransactionData> Transactions, List<FinanceDailyDocument> Daily, decimal Card, decimal Checking, decimal Savings, decimal Invested)
        Finance(IReadOnlyList<string> days, string today)
    {
        var transactions = new List<FinanceTransactionData>();
        var daily = new List<FinanceDailyDocument>();
        decimal checking = 4200m, savings = 8000m, invested = 24000m, cardOpen = 0m, cardClosed = 0m;
        string recent = DayKey.AddDays(today, -1);

        foreach (string day in days)
        {
            int dom = DayKey.Parse(day).Day;
            int counter = 0;

            // Writes the transaction only; the balance of the account is the caller's business.
            void Record(string merchant, string description, string category, decimal amount, FinanceTransactionDirection direction, string account)
            {
                bool pending = string.CompareOrdinal(day, recent) >= 0 && direction == FinanceTransactionDirection.Out && Unit($"pending|{day}|{counter}") < 0.3;
                transactions.Add(new FinanceTransactionData
                {
                    ProviderId = $"demo-transaction-{day}-{counter++}",
                    AccountId = account,
                    Date = day,
                    Amount = amount,
                    Direction = direction,
                    Description = description,
                    Merchant = merchant,
                    Category = category,
                    Status = pending ? FinanceTransactionStatus.Pending : FinanceTransactionStatus.Posted,
                });
            }

            void Add(string merchant, string description, string category, decimal amount, FinanceTransactionDirection direction, string account)
            {
                Record(merchant, description, category, amount, direction, account);
                if (account == CardId)
                {
                    // A purchase raises the open bill; a refund lowers it.
                    cardOpen += direction == FinanceTransactionDirection.Out ? amount : -amount;
                }
                else if (direction == FinanceTransactionDirection.In)
                {
                    checking += amount;
                }
                else
                {
                    checking -= amount;
                }
            }

            if (dom == 5)
            {
                Add("Empresa Exemplo", "SALARIO EMPRESA EXEMPLO", "Salary", 9200m, FinanceTransactionDirection.In, CheckingId);
            }

            if (dom == 8)
            {
                Add("Aluguel Exemplo", "ALUGUEL EXEMPLO", "Rent", 1800m, FinanceTransactionDirection.Out, CheckingId);
            }

            if (dom == 12)
            {
                Add("Streaming Exemplo", "STREAMING EXEMPLO", "Video streaming", 39.90m, FinanceTransactionDirection.Out, CardId);
            }

            if (dom == 15)
            {
                Add("Internet Exemplo", "INTERNET EXEMPLO", "Internet", 119.90m, FinanceTransactionDirection.Out, CheckingId);
            }

            if (dom == 18)
            {
                Add("Energia Exemplo", "ENERGIA EXEMPLO", "Electricity", Between($"energy|{day}", 140m, 220m), FinanceTransactionDirection.Out, CheckingId);
            }

            if (dom == 20)
            {
                // Between the owner's own accounts: a debit on one side, a credit on the other, never spending.
                Record("Banco Exemplo", "TRANSFERENCIA PARA POUPANCA EXEMPLO", "Same person transfer", 300m, FinanceTransactionDirection.Out, CheckingId);
                Record("Banco Exemplo", "TRANSFERENCIA DA CONTA CORRENTE EXEMPLO", "Same person transfer", 300m, FinanceTransactionDirection.In, SavingsId);
                checking -= 300m;
                savings += 300m;
            }

            if (dom == 27)
            {
                Record("Banco Exemplo", "TRANSFERENCIA DA POUPANCA EXEMPLO", "Same person transfer", 120m, FinanceTransactionDirection.In, CheckingId);
                Record("Banco Exemplo", "TRANSFERENCIA PARA CONTA CORRENTE EXEMPLO", "Same person transfer", 120m, FinanceTransactionDirection.Out, SavingsId);
                checking += 120m;
                savings -= 120m;
            }

            if (dom == 22)
            {
                Add("Loja Exemplo", "ESTORNO LOJA EXEMPLO", "Shopping", 49.90m, FinanceTransactionDirection.In, CardId);
            }

            int count = 1 + (int)(Unit($"count|{day}") * 3);
            for (int i = 0; i < count; i++)
            {
                Spend spend = DailySpends[(int)(Unit($"spend|{day}|{i}") * DailySpends.Length)];
                string account = Unit($"account|{day}|{i}") < 0.7 ? CardId : CheckingId;
                Add(spend.Merchant, spend.Description, spend.Category, Between($"amount|{day}|{i}", spend.Min, spend.Max), FinanceTransactionDirection.Out, account);
            }

            if (dom == 3)
            {
                cardClosed += cardOpen;
                cardOpen = 0m;
            }

            if (dom == 6)
            {
                checking -= 500m;
                invested += 500m;
            }

            if (dom == 10)
            {
                if (cardClosed > 0m)
                {
                    // The same payment twice: out of the account and as the card shows it. Neither is spending.
                    Record("Banco Exemplo", "PAGAMENTO FATURA CARTAO EXEMPLO", "Credit card payment", cardClosed, FinanceTransactionDirection.Out, CheckingId);
                    Record("Banco Exemplo", "PAGAMENTO RECEBIDO CARTAO EXEMPLO", "Credit card payment", cardClosed, FinanceTransactionDirection.In, CardId);
                }

                checking -= cardClosed;
                cardClosed = 0m;
            }

            savings = Math.Round(savings * 1.0003m, 2);
            invested = Math.Round(invested * (1m + (0.0003m * (decimal)(0.5 + Unit($"yield|{day}")))), 2);

            decimal total = Math.Round(checking + savings, 2);
            decimal debt = Math.Round(cardOpen + cardClosed, 2);
            daily.Add(new FinanceDailyDocument { Day = day, TotalBalance = total, Invested = invested, CardDebt = debt, NetWorth = Math.Round(total + invested - debt, 2) });
        }

        return (transactions, daily, Math.Round(cardOpen + cardClosed, 2), Math.Round(checking, 2), savings, invested);
    }

    // One bill per closing (day 3, due day 10). A cycle closes on the 3rd: purchases from the 4th to the next 3rd belong to it, minus
    // refunds and without the payments. The cycle still open at the end has a bill with status Open, as the screen and the
    // upcoming-bills window expect; the query ignores it as the base of the open cycle, as it does for any provider.
    private static List<FinanceBillDocument> Bills(List<FinanceTransactionData> transactions, string today)
    {
        DateOnly todayDate = DayKey.Parse(today);
        var bills = new List<FinanceBillDocument>();
        for (int offset = -3; offset <= 1; offset++)
        {
            var month = new DateOnly(todayDate.Year, todayDate.Month, 1).AddMonths(offset);
            DateOnly closing = new(month.Year, month.Month, 3);
            DateOnly due = new(month.Year, month.Month, 10);
            DateOnly cycleStart = closing.AddMonths(-1).AddDays(1);
            string from = DayKey.ToText(cycleStart);
            string to = DayKey.ToText(closing);
            decimal total = transactions
                .Where(t => t.AccountId == CardId && t.Category != "Credit card payment"
                    && string.CompareOrdinal(t.Date, from) >= 0 && string.CompareOrdinal(t.Date, to) <= 0)
                .Sum(t => t.Direction == FinanceTransactionDirection.In ? -t.Amount : t.Amount);
            if (total <= 0m)
            {
                continue;
            }

            FinanceBillStatus status = due < todayDate ? FinanceBillStatus.Paid : closing <= todayDate ? FinanceBillStatus.Closed : FinanceBillStatus.Open;
            bills.Add(new FinanceBillDocument
            {
                ProviderId = $"demo-bill-{month.Year:0000}-{month.Month:00}",
                AccountId = CardId,
                DueDate = DayKey.ToText(due),
                ClosingDate = DayKey.ToText(closing),
                Total = total,
                MinimumPayment = Math.Round(total * 0.15m, 2),
                Status = status,
            });
        }

        return bills;
    }

    private static List<AiDailyDocument> AiDaily(IReadOnlyList<string> days)
    {
        var result = new List<AiDailyDocument>();
        (string Provider, double Base)[] scale = [("claude", 9_000_000), ("codex", 3_500_000), ("gemini", 1_200_000)];
        foreach ((string provider, double baseTokens) in scale)
        {
            foreach (string day in days)
            {
                double weekend = DayKey.Parse(day).DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday ? 0.3 : 1.0;
                double volume = baseTokens * weekend * (0.5 + Unit($"ai|{provider}|{day}"));
                long input = (long)(volume * 0.04);
                long output = (long)(volume * 0.02);
                long cacheWrite = (long)(volume * 0.1);
                long cacheRead = (long)volume - input - output - cacheWrite;
                result.Add(new AiDailyDocument
                {
                    Provider = provider,
                    Day = day,
                    InputTokens = input,
                    OutputTokens = output,
                    CacheReadTokens = cacheRead,
                    CacheWriteTokens = cacheWrite,
                    TotalTokens = input + output + cacheRead + cacheWrite,
                });
            }
        }

        return result;
    }

    private static List<AiStatusDocument> AiStatus(List<AiDailyDocument> daily, string today, DateTimeOffset now)
    {
        DateOnly todayDate = DayKey.Parse(today);
        string cycleFrom = DayKey.ToText(new DateOnly(todayDate.Year, todayDate.Month, 1));
        string weekFrom = DayKey.AddDays(today, -6);
        var cycleStart = new DateTimeOffset(todayDate.Year, todayDate.Month, 1, 0, 0, 0, TimeSpan.Zero);
        var statuses = new List<AiStatusDocument>();
        foreach (string provider in Providers)
        {
            long Sum(string from) => daily.Where(d => d.Provider == provider && string.CompareOrdinal(d.Day, from) >= 0).Sum(d => d.TotalTokens);
            long cycle = Sum(cycleFrom);
            (string? name, decimal? price) = provider switch
            {
                "claude" => ("Plano Exemplo Max", (decimal?)100m),
                "codex" => ("Plano Exemplo Plus", 20m),
                _ => (null, null),
            };
            statuses.Add(new AiStatusDocument
            {
                Provider = provider,
                FiveHourPercent = Math.Round(20 + (Unit($"5h|{provider}|{today}") * 60), 1),
                FiveHourResetsAt = now.AddMinutes(40 + (int)(Unit($"5hr|{provider}") * 200)),
                WeeklyPercent = Math.Round(30 + (Unit($"week|{provider}|{today}") * 50), 1),
                WeeklyResetsAt = now.AddHours(24 + (int)(Unit($"weekr|{provider}") * 100)),
                FiveHourTokens = daily.First(d => d.Provider == provider && d.Day == today).TotalTokens / 3,
                WeekTokens = Sum(weekFrom),
                CycleTokens = cycle,
                SubscriptionName = name,
                SubscriptionPrice = price,
                Currency = price is null ? null : "USD",
                CycleStart = price is null ? null : cycleStart,
                CycleEnd = price is null ? null : cycleStart.AddMonths(1),
                CostPerMillionTokens = price is null || cycle == 0 ? null : Math.Round(price.Value / (cycle / 1_000_000m), 4),
                UpdatedAt = now,
            });
        }

        return statuses;
    }

    private static List<SitesDailyDocument> SitesDaily(IReadOnlyList<string> days)
    {
        var result = new List<SitesDailyDocument>();
        foreach (string day in days)
        {
            double weekend = DayKey.Parse(day).DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday ? 0.7 : 1.0;
            long visits = (long)(420 * weekend * (0.6 + Unit($"visits|exemplo|{day}")));
            result.Add(new SitesDailyDocument
            {
                Site = "exemplo",
                Day = day,
                Visits = visits,
                PageViews = (long)(visits * 1.8),
                Requests = visits * 35,
                UniqueVisitors = (long)(visits * 0.7),
                Bytes = visits * 35 * 45_000,
            });

            // The second site has no proxy: only Web Analytics numbers exist.
            long portfolioVisits = (long)(60 * (0.4 + Unit($"visits|portfolio|{day}")));
            result.Add(new SitesDailyDocument { Site = "portfolio", Day = day, Visits = portfolioVisits, PageViews = (long)(portfolioVisits * 1.4) });
        }

        return result;
    }

    private static List<SiteCheckDocument> SiteChecks(DateTimeOffset now, string today, TimeProvider time)
    {
        var result = new List<SiteCheckDocument>();
        // Checks sit on a fixed two-hour grid, so regenerating later only adds newer points.
        DateTimeOffset latest = new(now.Year, now.Month, now.Day, now.Hour - (now.Hour % 2), 0, 0, TimeSpan.Zero);
        int steps = (int)(AllstatsDatabase.SitesChecksRetention.TotalHours / 2);
        (string Site, int Latency, int CertificateExpiresInDays)[] sites = [("exemplo", 120, 47), ("portfolio", 220, 9)];
        DateOnly todayDate = DayKey.Parse(today);
        foreach ((string site, int latency, int expiresIn) in sites)
        {
            DateOnly expires = todayDate.AddDays(expiresIn);
            for (int i = 0; i < steps; i++)
            {
                DateTimeOffset at = latest.AddHours(-2 * i);
                string key = $"check|{site}|{at:O}";
                bool up = Unit(key) >= (site == "portfolio" ? 0.012 : 0.002);
                DateOnly checkDay = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, time.LocalTimeZone).DateTime);
                result.Add(new SiteCheckDocument
                {
                    Site = site,
                    At = at,
                    IsUp = up,
                    HttpStatus = up ? 200 : 503,
                    LatencyMs = up ? latency + (int)(Unit(key + "|latency") * 180) : null,
                    CertificateDaysLeft = expires.DayNumber - checkDay.DayNumber,
                });
            }
        }

        return result;
    }

    private static (List<StravaActivityData> Activities, List<StravaActivityDetailData> Details) Training(IReadOnlyList<string> days, TimeProvider time)
    {
        var activities = new List<StravaActivityData>();
        var details = new List<StravaActivityDetailData>();
        for (int index = 0; index < days.Count; index++)
        {
            string day = days[index];
            DayOfWeek weekday = DayKey.Parse(day).DayOfWeek;
            if (Unit($"train-skip|{day}") < 0.15)
            {
                continue;
            }

            (string Sport, string Name, double Km, double PaceFactor)? plan = weekday switch
            {
                DayOfWeek.Tuesday => ("Run", "Corrida leve", 6 + (Unit($"km|{day}") * 4), 1.06),
                DayOfWeek.Wednesday => ("WeightTraining", "Musculação", 0, 1),
                DayOfWeek.Thursday => ("Run", "Intervalado", 7 + (Unit($"km|{day}") * 3), 0.95),
                DayOfWeek.Saturday => ("Run", "Longão de sábado", 12 + (Unit($"km|{day}") * 10), 1.03),
                DayOfWeek.Sunday when index % 2 == 0 => ("Ride", "Pedal de domingo", 30 + (Unit($"km|{day}") * 35), 1),
                _ => null,
            };
            if (plan is not { } p)
            {
                continue;
            }

            long id = 9_000_000_000 + (index * 10);
            DateTime localStart = DayKey.Parse(day).ToDateTime(new TimeOnly(6, 20)).AddMinutes((int)(Unit($"start|{day}") * 40));
            DateTimeOffset start = new(TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(localStart, DateTimeKind.Unspecified), time.LocalTimeZone), TimeSpan.Zero);
            double meters = Math.Round(p.Km * 1000);
            double speed = p.Sport switch
            {
                "Run" => 1000 / ((300 + (Unit($"pace|{day}") * 40)) * p.PaceFactor),
                "Ride" => 7 + (Unit($"speed|{day}") * 2.5),
                _ => 0,
            };
            int moving = p.Sport == "WeightTraining" ? 2700 + (int)(Unit($"gym|{day}") * 1200) : (int)Math.Round(meters / speed);
            double heart = p.Sport == "WeightTraining" ? 112 + (Unit($"hr|{day}") * 15) : 138 + (Unit($"hr|{day}") * 22);
            double elevation = p.Sport switch
            {
                "Run" => Math.Round(p.Km * (4 + (Unit($"elev|{day}") * 8))),
                "Ride" => Math.Round(p.Km * (6 + (Unit($"elev|{day}") * 10))),
                _ => 0,
            };
            double effort = Math.Round(moving / 60.0 * (heart - 100) / 40 * 1.1);
            var efforts = new List<StravaBestEffortDocument>();
            if (p.Sport == "Run")
            {
                foreach ((string name, double distance, double factor) in new[] { ("1k", 1000.0, 0.92), ("1 mile", 1609.34, 0.94), ("5k", 5000.0, 0.97), ("10k", 10000.0, 0.99), ("Half-Marathon", 21097.5, 1.01) })
                {
                    if (meters >= distance)
                    {
                        efforts.Add(new StravaBestEffortDocument { Name = name, DistanceMeters = distance, ElapsedSeconds = (int)Math.Round(distance / speed * factor) });
                    }
                }
            }

            var summary = new
            {
                id,
                name = p.Name,
                sport_type = p.Sport,
                start_date = start.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture),
                distance = meters,
                moving_time = moving,
                elapsed_time = moving + 120,
                total_elevation_gain = elevation,
                average_speed = Math.Round(speed, 3),
                average_heartrate = Math.Round(heart, 1),
                suffer_score = effort,
            };
            activities.Add(new StravaActivityData(id, day, start, p.Sport, p.Name, JsonSerializer.Serialize(summary))
            {
                DistanceMeters = meters > 0 ? meters : null,
                MovingSeconds = moving,
                ElapsedSeconds = moving + 120,
                ElevationGainMeters = elevation,
                AverageSpeed = speed > 0 ? Math.Round(speed, 3) : null,
                MaxSpeed = speed > 0 ? Math.Round(speed * 1.35, 3) : null,
                AverageHeartRate = Math.Round(heart, 1),
                MaxHeartRate = Math.Round(heart + 18 + (Unit($"hrmax|{day}") * 10), 1),
                AverageCadence = p.Sport == "Run" ? 82 + Math.Round(Unit($"cad|{day}") * 6) : null,
                AverageWatts = p.Sport == "Ride" ? 150 + Math.Round(Unit($"watts|{day}") * 60) : null,
                RelativeEffort = effort,
                GearId = p.Sport switch { "Run" => "demo-shoe-a", "Ride" => "demo-bike", _ => null },
                PrCount = Unit($"pr|{day}") < 0.08 ? 1 : 0,
                AchievementCount = (int)(Unit($"ach|{day}") * 4),
                KudosCount = (int)(Unit($"kudos|{day}") * 12),
            });
            double calories = Math.Round(moving / 60.0 * (p.Sport == "WeightTraining" ? 6 : 11));
            details.Add(new StravaActivityDetailData(
                id,
                JsonSerializer.Serialize(new { id, calories, device_name = "Relógio Exemplo", best_efforts = efforts.Select(e => new { name = e.Name, distance = e.DistanceMeters, elapsed_time = e.ElapsedSeconds }) }),
                calories,
                efforts));
        }

        return (activities, details);
    }

    private static StravaAthleteData Athlete(IReadOnlyList<StravaActivityData> activities, DateTimeOffset now)
    {
        double run = activities.Where(a => a.SportType == "Run").Sum(a => a.DistanceMeters ?? 0);
        double ride = activities.Where(a => a.SportType == "Ride").Sum(a => a.DistanceMeters ?? 0);
        var athlete = new
        {
            id = 1,
            firstname = "Ana",
            lastname = "Exemplo",
            shoes = new object[]
            {
                new { id = "demo-shoe-a", name = "Tênis Exemplo A", distance = Math.Round(run * 0.55), retired = false },
                new { id = "demo-shoe-b", name = "Tênis Exemplo B", distance = Math.Round(run * 0.45 + 310_000), retired = true },
            },
            bikes = new object[] { new { id = "demo-bike", name = "Bicicleta Exemplo", distance = Math.Round(ride + 1_200_000), retired = false } },
        };
        return new StravaAthleteData(now, JsonSerializer.Serialize(athlete), null, null);
    }

    private static List<HealthDailyDocument> Health(IReadOnlyList<string> days, TimeProvider time)
    {
        var result = new List<HealthDailyDocument>();
        foreach (string day in days)
        {
            double active = DayKey.Parse(day).DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday ? 1.15 : 1.0;
            int steps = (int)((4000 + (Unit($"steps|{day}") * 9000)) * active);
            int asleep = 330 + (int)(Unit($"sleep|{day}") * 170);
            int awake = 12 + (int)(Unit($"awake|{day}") * 35);
            int deep = (int)(asleep * (0.13 + (Unit($"deep|{day}") * 0.09)));
            int rem = (int)(asleep * (0.18 + (Unit($"rem|{day}") * 0.07)));
            DateTime wakeLocal = DayKey.Parse(day).ToDateTime(new TimeOnly(6, 10)).AddMinutes((int)(Unit($"wake|{day}") * 80));
            DateTimeOffset wake = new(TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(wakeLocal, DateTimeKind.Unspecified), time.LocalTimeZone), TimeSpan.Zero);
            result.Add(new HealthDailyDocument
            {
                Day = day,
                Steps = steps,
                ActiveZoneMinutes = (int)(10 + (Unit($"azm|{day}") * 60)),
                RestingHeartRate = 56 + (int)(Unit($"rhr|{day}") * 5),
                HeartRateVariabilityMs = Math.Round(38 + (Unit($"hrv|{day}") * 24), 1),
                Spo2Percent = Unit($"spo2gap|{day}") < 0.2 ? null : Math.Round(94 + (Unit($"spo2|{day}") * 4), 1),
                SleepMinutes = asleep,
                SleepEnd = wake,
                SleepStart = wake.AddMinutes(-(asleep + awake)),
                SleepInBedMinutes = asleep + awake,
                SleepDeepMinutes = deep,
                SleepRemMinutes = rem,
                SleepLightMinutes = asleep - deep - rem,
                SleepAwakeMinutes = awake,
                SleepToFallAsleepMinutes = 4 + (int)(Unit($"fall|{day}") * 22),
                WeightKg = Unit($"weightday|{day}") < 0.33 ? Math.Round(77 + (Unit($"weight|{day}") * 1.5), 1) : null,
                DistanceKm = Math.Round(steps * 0.00075, 2),
            });
        }

        return result;
    }
}
