using System.ComponentModel;
using Allstats.Core.Collection;
using Allstats.Core.Overview;
using Allstats.Data.Archive;
using Allstats.Data.Documents;
using Allstats.Data.Overview;
using Allstats.Data.Repositories;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace Allstats.Mcp.Tools;

/// <summary>
/// Finance (Pluggy): accounts, transactions, card bills, investments and daily balances, plus the analyses an assistant asks
/// for most (spending by category or payee, money in and out per month, recurring charges). "Spending" is always the app's
/// (<see cref="SpendingRules"/>): card purchases and bank debits, without bill payments and transfers between own accounts.
/// </summary>
[McpServerToolType]
public sealed class FinanceTools
{
    /// <summary>Most transactions one call reads to filter or add up (about years of a busy account).</summary>
    public const int ScanLimit = 50_000;

    private const string SpendingNote =
        "Gasto = compras no cartão e débitos em conta, sem pagamento de fatura e sem transferência entre contas próprias, como no app. ";

    private readonly IFinanceOverviewQuery _overview;
    private readonly IFinanceAccountRepository _accounts;
    private readonly IFinanceBillRepository _bills;
    private readonly IFinanceInvestmentRepository _investments;
    private readonly IFinanceDailyRepository _daily;
    private readonly ArchiveReader _archive;
    private readonly FieldReader _fields;
    private readonly TimeProvider _time;

    /// <summary>Creates the tools.</summary>
    public FinanceTools(
        IFinanceOverviewQuery overview,
        IFinanceAccountRepository accounts,
        IFinanceBillRepository bills,
        IFinanceInvestmentRepository investments,
        IFinanceDailyRepository daily,
        ArchiveReader archive,
        FieldReader fields,
        TimeProvider time)
    {
        _overview = overview;
        _accounts = accounts;
        _bills = bills;
        _investments = investments;
        _daily = daily;
        _archive = archive;
        _fields = fields;
        _time = time;
    }

    /// <summary>The finance summary the app's overview shows.</summary>
    [McpServerTool(Name = "finance_overview", Title = "Resumo das finanças", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description(
        "Resumo das finanças como na tela do Allstats: saldo, investido, dívida de cartão, patrimônio e sua evolução, gastos do mês contra o mesmo trecho do mês passado " +
        "(total e por categoria), maiores gastos do mês, próximas faturas e cada cartão (limite, fatura aberta estimada e próxima fatura fechada).")]
    public async Task<string> Overview(CancellationToken cancellationToken) =>
        McpJson.Write(await _overview.GetAsync(cancellationToken).ConfigureAwait(false));

    /// <summary>Every account.</summary>
    [McpServerTool(Name = "finance_accounts", Title = "Contas", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Contas bancárias e cartões: instituição, nome, tipo, moeda, saldo e limite. O account_id serve para filtrar as outras ferramentas de finanças.")]
    public async Task<string> Accounts(CancellationToken cancellationToken)
    {
        IReadOnlyList<FinanceAccountDocument> accounts = await _accounts.GetAllAsync(cancellationToken).ConfigureAwait(false);
        List<AccountResult> items = accounts
            .OrderBy(a => a.Institution, StringComparer.Ordinal).ThenBy(a => a.Name, StringComparer.Ordinal)
            .Select(a => new AccountResult(a.ProviderId, a.Institution, a.Name, a.Kind, a.Currency, a.Balance, a.CreditLimit, a.AvailableCredit, a.UpdatedAt))
            .ToList();
        return McpJson.WriteList(items, false);
    }

    /// <summary>Transactions in a date range, optionally searched and filtered.</summary>
    [McpServerTool(Name = "finance_transactions", Title = "Transações", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description(
        "Transações da mais recente para a mais antiga, com descrição, estabelecimento, categoria (da Pluggy e em português), valor positivo, direção (in = entrada, out = saída), " +
        "conta e se conta como gasto. Busca por texto na descrição e no estabelecimento (sem diferenciar maiúsculas e acentos) e filtra por categoria, direção, conta e valor. " +
        "Os totais (matched, total_in, total_out, total_spending) somam tudo o que casou no período, mesmo além do limit.")]
    public async Task<string> Transactions(
        [Description("Dia inicial, yyyy-MM-dd. Padrão: 30 dias antes de to.")] string? from = null,
        [Description("Dia final, yyyy-MM-dd. Padrão: hoje.")] string? to = null,
        [Description("Um mês inteiro, yyyy-MM, no lugar de from/to.")] string? month = null,
        [Description("Só as transações desta conta (account_id de finance_accounts).")] string? account_id = null,
        [Description("Texto a procurar na descrição ou no estabelecimento, por exemplo uber.")] string? query = null,
        [Description("Categoria, como a Pluggy manda (Groceries) ou em português (Mercado).")] string? category = null,
        [Description("in (entradas) ou out (saídas).")] string? direction = null,
        [Description("Só valores a partir deste.")] decimal? min_amount = null,
        [Description("Só valores até este.")] decimal? max_amount = null,
        [Description("true para só o que conta como gasto.")] bool? spending_only = null,
        [Description("Máximo de itens, de 1 a 1000. Padrão: 200.")] int? limit = null,
        CancellationToken cancellationToken = default)
    {
        DayPeriod period = ToolInput.Period(from, to, month, _time);
        string? account = ToolInput.Identifier(account_id, nameof(account_id));
        var filter = new TransactionFilter(
            ToolInput.Text(query, nameof(query)) is { } text ? ToolInput.Fold(text) : null,
            ToolInput.Text(category, nameof(category)) is { } cat ? ToolInput.Fold(cat) : null,
            direction is null ? null : ToolInput.Choice(direction, nameof(direction), "out", "in", "out") == "in" ? FinanceTransactionDirection.In : FinanceTransactionDirection.Out,
            ToolInput.Amount(min_amount, nameof(min_amount)),
            ToolInput.Amount(max_amount, nameof(max_amount)),
            spending_only == true);
        int max = ToolInput.Limit(limit);

        Ledger ledger = await LoadAsync(period, account, cancellationToken).ConfigureAwait(false);
        List<Row> matched = ledger.Rows.Where(filter.Matches).ToList();
        List<TransactionResult> items = matched.Take(max).Select(r => r.ToResult()).ToList();
        decimal totalIn = matched.Where(r => r.Doc.Direction == FinanceTransactionDirection.In).Sum(r => r.Doc.Amount);
        decimal totalOut = matched.Where(r => r.Doc.Direction == FinanceTransactionDirection.Out).Sum(r => r.Doc.Amount);
        decimal spending = matched.Where(r => r.IsSpending).Sum(r => r.Doc.Amount);
        bool truncated = matched.Count > max || ledger.Truncated;
        return McpJson.WriteFitted(items, truncated, (fitted, cut) =>
            new TransactionsResult(period.From, period.To, fitted.Count, cut, matched.Count, totalIn, totalOut, spending, fitted));
    }

    /// <summary>Spending added up by category, payee, account or time.</summary>
    [McpServerTool(Name = "finance_spending", Title = "Gastos agrupados", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description(
        SpendingNote +
        "Soma os gastos de um período agrupados por categoria, estabelecimento, conta, mês, semana, dia da semana ou dia, com a parte de cada grupo e a comparação com o período anterior " +
        "(o mesmo trecho do mês anterior quando se pede um month; senão, o mesmo número de dias logo antes). Aceita os mesmos filtros de busca de finance_transactions.")]
    public async Task<string> Spending(
        [Description("Dia inicial, yyyy-MM-dd. Padrão: 30 dias antes de to.")] string? from = null,
        [Description("Dia final, yyyy-MM-dd. Padrão: hoje.")] string? to = null,
        [Description("Um mês inteiro, yyyy-MM, no lugar de from/to (o mês atual vai até hoje).")] string? month = null,
        [Description("category (padrão), merchant, account, month, week, weekday ou day.")] string? group_by = null,
        [Description("Só as transações desta conta (account_id de finance_accounts).")] string? account_id = null,
        [Description("Texto a procurar na descrição ou no estabelecimento.")] string? query = null,
        [Description("Categoria, como a Pluggy manda ou em português.")] string? category = null,
        [Description("Comparar com o período anterior. Padrão: true.")] bool? compare = null,
        [Description("Máximo de grupos, de 1 a 500. Padrão: 50.")] int? limit = null,
        CancellationToken cancellationToken = default)
    {
        DayPeriod period = ToolInput.Period(from, to, month, _time);
        string grouping = ToolInput.Choice(group_by, nameof(group_by), "category", "category", "merchant", "account", "month", "week", "weekday", "day");
        string? account = ToolInput.Identifier(account_id, nameof(account_id));
        var filter = new TransactionFilter(
            ToolInput.Text(query, nameof(query)) is { } text ? ToolInput.Fold(text) : null,
            ToolInput.Text(category, nameof(category)) is { } cat ? ToolInput.Fold(cat) : null,
            null,
            null,
            null,
            true);
        int max = ToolInput.Number(limit, nameof(limit), 50, 1, 500);
        bool withPrevious = compare ?? true;
        DayPeriod previous = period.Previous();

        Ledger ledger = await LoadAsync(withPrevious ? new DayPeriod(previous.From, period.To, null) : period, account, cancellationToken).ConfigureAwait(false);
        List<Row> current = ledger.Rows.Where(r => period.Contains(r.Doc.Date) && filter.Matches(r)).ToList();
        List<Row> before = withPrevious ? ledger.Rows.Where(r => previous.Contains(r.Doc.Date) && filter.Matches(r)).ToList() : [];

        decimal total = current.Sum(r => r.Doc.Amount);
        bool timeGrouping = grouping is "month" or "week" or "day";
        Dictionary<string, decimal> beforeByKey = timeGrouping
            ? []
            : before.GroupBy(r => GroupKey(r, grouping), StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Sum(r => r.Doc.Amount), StringComparer.Ordinal);

        IEnumerable<SpendingGroup> groups = current
            .GroupBy(r => GroupKey(r, grouping), StringComparer.Ordinal)
            .Select(g =>
            {
                decimal sum = g.Sum(r => r.Doc.Amount);
                decimal? previousSum = withPrevious && !timeGrouping ? beforeByKey.GetValueOrDefault(g.Key) : null;
                return new SpendingGroup(
                    g.Key,
                    GroupLabel(g, grouping),
                    sum,
                    g.Count(),
                    Figures.Percent(sum, total),
                    previousSum,
                    previousSum is { } p ? Figures.Change(sum, p) : null);
            });
        List<SpendingGroup> ordered = timeGrouping
            ? groups.OrderBy(g => g.Key, StringComparer.Ordinal).ToList()
            : groups.OrderByDescending(g => g.Total).ThenBy(g => g.Key, StringComparer.Ordinal).ToList();

        PreviousTotals? previousTotals = withPrevious
            ? new PreviousTotals(previous.From, previous.To, before.Sum(r => r.Doc.Amount), before.Count)
            : null;
        List<SpendingGroup> items = ordered.Take(max).ToList();
        return McpJson.WriteFitted(items, ordered.Count > max || ledger.Truncated, (fitted, cut) => new SpendingResult(
            period.From,
            period.To,
            grouping,
            total,
            current.Count,
            previousTotals,
            previousTotals is null ? null : Figures.Change(total, previousTotals.Total),
            fitted.Count,
            cut,
            fitted));
    }

    /// <summary>Money in, money spent and what was left, per month.</summary>
    [McpServerTool(Name = "finance_cashflow", Title = "Entradas e gastos por mês", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description(
        SpendingNote +
        "Por mês: entradas (dinheiro que entrou nas contas, sem cartões e sem transferência entre contas próprias), gastos, sobra (entradas menos gastos), " +
        "taxa de poupança e o patrimônio no fim do mês (última fotografia diária). Traz também totais e médias dos meses.")]
    public async Task<string> Cashflow(
        [Description("Quantos meses, contando o último, de 1 a 24. Padrão: 6.")] int? months = null,
        [Description("O último mês, yyyy-MM. Padrão: o mês atual (até hoje).")] string? to_month = null,
        CancellationToken cancellationToken = default)
    {
        int count = ToolInput.Number(months, nameof(months), 6, 1, 24);
        DateOnly today = DayKey.Parse(DayKey.Today(_time));
        DateOnly lastMonth = to_month is null ? new DateOnly(today.Year, today.Month, 1) : ToolInput.MonthStart(to_month, nameof(to_month));
        if (lastMonth > today)
        {
            throw new McpException("O mês pedido ainda não começou.");
        }

        DateOnly first = lastMonth.AddMonths(-(count - 1));
        DateOnly end = lastMonth.AddMonths(1).AddDays(-1);
        var period = new DayPeriod(DayKey.ToText(first), DayKey.ToText(end > today ? today : end), null);

        Ledger ledger = await LoadAsync(period, null, cancellationToken).ConfigureAwait(false);
        IReadOnlyList<FinanceDailyDocument> snapshots = await _daily.GetRangeAsync(period.From, period.To, cancellationToken).ConfigureAwait(false);

        var rows = new List<CashflowMonth>(count);
        for (int i = 0; i < count; i++)
        {
            string key = ToolInput.MonthKey(first.AddMonths(i));
            List<Row> inMonth = ledger.Rows.Where(r => ToolInput.MonthKey(r.Doc.Date) == key).ToList();
            decimal income = inMonth.Where(r => r.IsIncome).Sum(r => r.Doc.Amount);
            decimal spending = inMonth.Where(r => r.IsSpending).Sum(r => r.Doc.Amount);
            FinanceDailyDocument? snapshot = snapshots.Where(s => ToolInput.MonthKey(s.Day) == key).MaxBy(s => s.Day, StringComparer.Ordinal);
            rows.Add(new CashflowMonth(key, income, spending, income - spending, Figures.Percent(income - spending, income), inMonth.Count, snapshot?.NetWorth, snapshot?.Day));
        }

        decimal totalIncome = rows.Sum(r => r.Income);
        decimal totalSpending = rows.Sum(r => r.Spending);
        return McpJson.Write(new CashflowResult(
            period.From,
            period.To,
            ledger.Truncated,
            totalIncome,
            totalSpending,
            totalIncome - totalSpending,
            Figures.Percent(totalIncome - totalSpending, totalIncome),
            Math.Round(totalIncome / count, 2),
            Math.Round(totalSpending / count, 2),
            rows));
    }

    /// <summary>Payees charged month after month: subscriptions, fixed bills and habits.</summary>
    [McpServerTool(Name = "finance_recurring", Title = "Gastos recorrentes e assinaturas", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description(
        SpendingNote +
        "Encontra quem cobra todo mês (ou toda semana): assinaturas, contas fixas e hábitos. Para cada um: cadência, meses em que apareceu, valor médio, mínimo, máximo e último, " +
        "a próxima cobrança esperada, a média por mês, se o valor é estável, se parece assinatura e se ainda está ativo. É uma estimativa pelos nomes das transações.")]
    public async Task<string> Recurring(
        [Description("Quantos meses olhar para trás, contando o atual, de 3 a 13. Padrão: 6.")] int? months = null,
        [Description("Em quantos meses diferentes precisa aparecer, de 2 a 13. Padrão: 3.")] int? min_months = null,
        [Description("Máximo de itens, de 1 a 500. Padrão: 100.")] int? limit = null,
        CancellationToken cancellationToken = default)
    {
        int window = ToolInput.Number(months, nameof(months), 6, 3, 13);
        int needed = ToolInput.Number(min_months, nameof(min_months), 3, 2, 13);
        if (needed > window)
        {
            throw new McpException("O parâmetro min_months não pode passar de months.");
        }

        int max = ToolInput.Number(limit, nameof(limit), 100, 1, 500);
        string todayKey = DayKey.Today(_time);
        DateOnly today = DayKey.Parse(todayKey);
        DateOnly first = new DateOnly(today.Year, today.Month, 1).AddMonths(-(window - 1));
        var period = new DayPeriod(DayKey.ToText(first), todayKey, null);

        Ledger ledger = await LoadAsync(period, null, cancellationToken).ConfigureAwait(false);
        List<Charge> charges = ledger.Rows
            .Where(r => r.IsSpending)
            .Select(r => new Charge(r.Payee ?? "", r.Doc.Date, r.Doc.Amount, r.Doc.Category))
            .ToList();
        IReadOnlyList<RecurringCharge> found = FinanceAnalysis.Recurring(charges, window, needed, todayKey);
        List<RecurringResult> items = found.Take(max).Select(r => new RecurringResult(r, FinanceCategories.Label(r.Category))).ToList();
        decimal subscriptions = found.Where(r => r.LikelySubscription && r.Active).Sum(r => r.AverageAmount);
        return McpJson.WriteFitted(items, found.Count > max || ledger.Truncated, (fitted, cut) =>
            new RecurringListResult(period.From, period.To, subscriptions, fitted.Count, cut, fitted));
    }

    /// <summary>Card bills.</summary>
    [McpServerTool(Name = "finance_bills", Title = "Faturas de cartão", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Faturas fechadas de cartão de crédito (vencimento, fechamento, total, mínimo e situação), da mais recente para a mais antiga, com o nome do cartão. A fatura ainda aberta é estimada em finance_overview.")]
    public async Task<string> Bills(
        [Description("Máximo de itens, de 1 a 1000. Padrão: 200.")] int? limit = null,
        CancellationToken cancellationToken = default)
    {
        int max = ToolInput.Limit(limit);
        IReadOnlyList<FinanceBillDocument> bills = await _bills.GetAllAsync(cancellationToken).ConfigureAwait(false);
        Dictionary<string, FinanceAccountDocument> accounts = await AccountsAsync(cancellationToken).ConfigureAwait(false);
        List<BillResult> items = bills
            .OrderByDescending(b => b.DueDate, StringComparer.Ordinal)
            .Take(max)
            .Select(b => new BillResult(b.ProviderId, b.AccountId, AccountName(accounts.GetValueOrDefault(b.AccountId)), b.DueDate, b.ClosingDate, b.Total, b.MinimumPayment, b.Status))
            .ToList();
        return McpJson.WriteList(items, bills.Count > max);
    }

    /// <summary>Investments.</summary>
    [McpServerTool(Name = "finance_investments", Title = "Investimentos", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Investimentos com nome, tipo, saldo atual e a parte de cada um no total investido.")]
    public async Task<string> Investments(CancellationToken cancellationToken)
    {
        IReadOnlyList<FinanceInvestmentDocument> investments = await _investments.GetAllAsync(cancellationToken).ConfigureAwait(false);
        decimal total = investments.Sum(i => i.Balance);
        List<InvestmentResult> items = investments
            .OrderByDescending(i => i.Balance)
            .Select(i => new InvestmentResult(i.ProviderId, i.Name, i.Type, i.Balance, Figures.Percent(i.Balance, total)))
            .ToList();
        return McpJson.WriteList(items, false);
    }

    /// <summary>Daily balance snapshots.</summary>
    [McpServerTool(Name = "finance_daily", Title = "Saldo e patrimônio por dia", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Fotografia diária: saldo das contas, total investido, dívida de cartão e patrimônio líquido. Só existe a partir do primeiro dia em que o Allstats coletou.")]
    public async Task<string> Daily(
        [Description("Dia inicial, yyyy-MM-dd. Padrão: 30 dias antes de to.")] string? from = null,
        [Description("Dia final, yyyy-MM-dd. Padrão: hoje.")] string? to = null,
        CancellationToken cancellationToken = default)
    {
        (string start, string end) = ToolInput.Range(from, to, _time);
        IReadOnlyList<FinanceDailyDocument> days = await _daily.GetRangeAsync(start, end, cancellationToken).ConfigureAwait(false);
        List<DailyResult> items = days.Select(d => new DailyResult(d.Day, d.TotalBalance, d.Invested, d.CardDebt, d.NetWorth)).ToList();
        return McpJson.WriteList(items, false);
    }

    private async Task<Dictionary<string, FinanceAccountDocument>> AccountsAsync(CancellationToken cancellationToken) =>
        (await _accounts.GetAllAsync(cancellationToken).ConfigureAwait(false)).ToDictionary(a => a.ProviderId, StringComparer.Ordinal);

    private async Task<Ledger> LoadAsync(DayPeriod period, string? accountId, CancellationToken cancellationToken)
    {
        Dictionary<string, FinanceAccountDocument> accounts = await AccountsAsync(cancellationToken).ConfigureAwait(false);
        Page<FinanceTransactionDocument> page = await _archive
            .TransactionsAsync(period.From, period.To, accountId, ScanLimit, cancellationToken).ConfigureAwait(false);
        return new Ledger(page.Items.Select(t => new Row(t, accounts.GetValueOrDefault(t.AccountId), _fields)).ToList(), page.Truncated);
    }

    private static string GroupKey(Row row, string grouping) => grouping switch
    {
        "merchant" => FinanceAnalysis.PayeeKey(row.Payee ?? ""),
        "account" => row.Doc.AccountId,
        "month" => ToolInput.MonthKey(row.Doc.Date),
        "week" => TrainingRules.WeekStart(row.Doc.Date),
        "weekday" => ((int)DayKey.Parse(row.Doc.Date).DayOfWeek).ToString(System.Globalization.CultureInfo.InvariantCulture),
        "day" => row.Doc.Date,
        _ => row.Doc.Category?.Trim() ?? "",
    };

    private static string GroupLabel(IGrouping<string, Row> group, string grouping) => grouping switch
    {
        "merchant" => group
            .Select(r => r.Payee?.Trim())
            .Where(p => !string.IsNullOrEmpty(p))
            .GroupBy(p => p!, StringComparer.Ordinal)
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => g.Key)
            .FirstOrDefault() ?? "Sem descrição",
        "account" => AccountName(group.First().Account) ?? group.Key,
        "weekday" => Figures.Weekday(DayKey.Parse(group.First().Doc.Date).DayOfWeek),
        "category" => FinanceCategories.Label(group.Key),
        _ => group.Key,
    };

    private static string? AccountName(FinanceAccountDocument? account) =>
        account is null ? null : string.Join(" · ", new[] { account.Institution, account.Name }.Where(s => !string.IsNullOrWhiteSpace(s)));

    private sealed record Ledger(IReadOnlyList<Row> Rows, bool Truncated);

    /// <summary>A stored transaction with its account; its text is decrypted only when something reads it.</summary>
    private sealed class Row
    {
        private readonly FieldReader _fields;
        private bool _decrypted;
        private bool _failed;
        private string? _description;
        private string? _merchant;

        public Row(FinanceTransactionDocument doc, FinanceAccountDocument? account, FieldReader fields)
        {
            Doc = doc;
            Account = account;
            _fields = fields;
            IsSpending = SpendingRules.CountsAsSpending(doc, account?.Kind ?? FinanceAccountKind.Other);
            IsIncome = doc.Direction == FinanceTransactionDirection.In
                && account?.Kind != FinanceAccountKind.CreditCard
                && !FinanceCategories.IsOwnTransfer(doc.Category)
                && !FinanceCategories.IsCardPayment(doc.Category);
        }

        public FinanceTransactionDocument Doc { get; }

        public FinanceAccountDocument? Account { get; }

        public bool IsSpending { get; }

        public bool IsIncome { get; }

        public string? Description
        {
            get
            {
                Decrypt();
                return _description;
            }
        }

        public string? Merchant
        {
            get
            {
                Decrypt();
                return _merchant;
            }
        }

        /// <summary>Who was paid: the merchant, else the description.</summary>
        public string? Payee => string.IsNullOrWhiteSpace(Merchant) ? Description : Merchant;

        public TransactionResult ToResult()
        {
            Decrypt();
            return new TransactionResult(
                Doc.ProviderId, Doc.AccountId, AccountName(Account), Doc.Date, Doc.Amount, Doc.Direction, _description, _merchant,
                Doc.Category, FinanceCategories.Label(Doc.Category), Doc.Status, IsSpending, _failed ? true : null);
        }

        private void Decrypt()
        {
            if (_decrypted)
            {
                return;
            }

            _description = _fields.Read(Doc.DescriptionCipher, FinanceTransactionRepository.DescriptionContext, ref _failed);
            _merchant = _fields.Read(Doc.MerchantCipher, FinanceTransactionRepository.MerchantContext, ref _failed);
            _decrypted = true;
        }
    }

    /// <summary>The search and filters of the transaction tools; the text ones are already folded.</summary>
    private sealed record TransactionFilter(
        string? Query,
        string? Category,
        FinanceTransactionDirection? Direction,
        decimal? MinAmount,
        decimal? MaxAmount,
        bool SpendingOnly)
    {
        public bool Matches(Row row)
        {
            FinanceTransactionDocument t = row.Doc;
            if ((SpendingOnly && !row.IsSpending)
                || (Direction is { } direction && t.Direction != direction)
                || (MinAmount is { } min && t.Amount < min)
                || (MaxAmount is { } max && t.Amount > max))
            {
                return false;
            }

            if (Category is not null
                && ToolInput.Fold(t.Category ?? "") != Category
                && ToolInput.Fold(FinanceCategories.Label(t.Category)) != Category)
            {
                return false;
            }

            return Query is null
                || ToolInput.Fold(row.Description ?? "").Contains(Query, StringComparison.Ordinal)
                || ToolInput.Fold(row.Merchant ?? "").Contains(Query, StringComparison.Ordinal);
        }
    }

    private sealed record AccountResult(
        string AccountId, string Institution, string Name, FinanceAccountKind Kind, string Currency, decimal Balance,
        decimal? CreditLimit, decimal? AvailableCredit, DateTimeOffset UpdatedAt);

    private sealed record TransactionResult(
        string TransactionId, string AccountId, string? Account, string Date, decimal Amount, FinanceTransactionDirection Direction,
        string? Description, string? Merchant, string? Category, string CategoryLabel, FinanceTransactionStatus Status, bool CountsAsSpending,
        bool? DecryptError);

    private sealed record TransactionsResult(
        string From, string To, int Count, bool Truncated, int Matched, decimal TotalIn, decimal TotalOut, decimal TotalSpending,
        IReadOnlyList<TransactionResult> Items);

    private sealed record SpendingGroup(string Key, string Label, decimal Total, int Count, double? SharePercent, decimal? PreviousTotal, double? ChangePercent);

    private sealed record PreviousTotals(string From, string To, decimal Total, int Count);

    private sealed record SpendingResult(
        string From, string To, string GroupBy, decimal Total, int Transactions, PreviousTotals? Previous, double? ChangePercent,
        int Count, bool Truncated, IReadOnlyList<SpendingGroup> Groups);

    private sealed record CashflowMonth(
        string Month, decimal Income, decimal Spending, decimal Net, double? SavingsRatePercent, int Transactions, decimal? NetWorthEnd, string? NetWorthDay);

    private sealed record CashflowResult(
        string From, string To, bool Truncated, decimal TotalIncome, decimal TotalSpending, decimal TotalNet, double? SavingsRatePercent,
        decimal AverageIncome, decimal AverageSpending, IReadOnlyList<CashflowMonth> Months);

    private sealed record RecurringResult(
        string Label, string? Category, string CategoryLabel, string Cadence, int MonthsSeen, int Charges, decimal AverageAmount, decimal MinAmount,
        decimal MaxAmount, decimal LastAmount, string FirstDay, string LastDay, string? NextExpectedDay, decimal MonthlyAverage, bool AmountStable,
        bool LikelySubscription, bool Active)
    {
        public RecurringResult(RecurringCharge r, string categoryLabel)
            : this(
                r.Label, r.Category, categoryLabel, r.Cadence, r.MonthsSeen, r.Charges, r.AverageAmount, r.MinAmount, r.MaxAmount, r.LastAmount,
                r.FirstDay, r.LastDay, r.NextExpectedDay, r.MonthlyAverage, r.AmountStable, r.LikelySubscription, r.Active)
        {
        }
    }

    private sealed record RecurringListResult(
        string From, string To, decimal SubscriptionsMonthlyTotal, int Count, bool Truncated, IReadOnlyList<RecurringResult> Items);

    private sealed record BillResult(
        string BillId, string AccountId, string? Account, string DueDate, string? ClosingDate, decimal Total, decimal? MinimumPayment, FinanceBillStatus Status);

    private sealed record InvestmentResult(string InvestmentId, string Name, string? Type, decimal Balance, double? SharePercent);

    private sealed record DailyResult(string Day, decimal TotalBalance, decimal Invested, decimal CardDebt, decimal NetWorth);
}
