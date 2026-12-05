using System.ComponentModel;
using Allstats.Core.Overview;
using Allstats.Data.Archive;
using Allstats.Data.Documents;
using Allstats.Data.Repositories;
using ModelContextProtocol.Server;

namespace Allstats.Mcp.Tools;

/// <summary>Finance (Pluggy): accounts, transactions, card bills, investments and daily balances.</summary>
[McpServerToolType]
public sealed class FinanceTools
{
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
    [McpServerTool(Name = "finance_overview", Title = "Resumo das finanças", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Resumo das finanças: saldo, patrimônio, dívida de cartão, gastos do mês, próximas faturas, como na tela do Allstats.")]
    public async Task<string> Overview(CancellationToken cancellationToken) =>
        McpJson.Write(await _overview.GetAsync(cancellationToken).ConfigureAwait(false));

    /// <summary>Every account.</summary>
    [McpServerTool(Name = "finance_accounts", Title = "Contas", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Contas bancárias e cartões: instituição, nome, tipo, saldo e limite. O account_id serve para filtrar finance_transactions.")]
    public async Task<string> Accounts(CancellationToken cancellationToken)
    {
        IReadOnlyList<FinanceAccountDocument> accounts = await _accounts.GetAllAsync(cancellationToken).ConfigureAwait(false);
        List<AccountResult> items = accounts
            .OrderBy(a => a.Institution, StringComparer.Ordinal).ThenBy(a => a.Name, StringComparer.Ordinal)
            .Select(a => new AccountResult(a.ProviderId, a.Institution, a.Name, a.Kind, a.Currency, a.Balance, a.CreditLimit, a.AvailableCredit, a.UpdatedAt))
            .ToList();
        return McpJson.Write(ListResult<AccountResult>.Of(items, false));
    }

    /// <summary>Transactions in a date range.</summary>
    [McpServerTool(Name = "finance_transactions", Title = "Transações", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Transações com descrição, estabelecimento, categoria, valor e direção (in = entrada, out = saída), da mais recente para a mais antiga.")]
    public async Task<string> Transactions(
        [Description("Dia inicial, yyyy-MM-dd. Padrão: 30 dias antes de to.")] string? from = null,
        [Description("Dia final, yyyy-MM-dd. Padrão: hoje.")] string? to = null,
        [Description("Só as transações desta conta (account_id de finance_accounts).")] string? account_id = null,
        [Description("Máximo de itens, de 1 a 1000. Padrão: 200.")] int? limit = null,
        CancellationToken cancellationToken = default)
    {
        (string start, string end) = ToolInput.Range(from, to, _time);
        string? account = ToolInput.Identifier(account_id, nameof(account_id));
        Page<FinanceTransactionDocument> page = await _archive
            .TransactionsAsync(start, end, account, ToolInput.Limit(limit), cancellationToken).ConfigureAwait(false);

        List<TransactionResult> items = page.Items.Select(t =>
        {
            bool failed = false;
            string? description = _fields.Read(t.DescriptionCipher, FinanceTransactionRepository.DescriptionContext, ref failed);
            string? merchant = _fields.Read(t.MerchantCipher, FinanceTransactionRepository.MerchantContext, ref failed);
            return new TransactionResult(t.ProviderId, t.AccountId, t.Date, t.Amount, t.Direction, description, merchant, t.Category, t.Status, failed ? true : null);
        }).ToList();
        return McpJson.Write(ListResult<TransactionResult>.Of(items, page.Truncated));
    }

    /// <summary>Card bills.</summary>
    [McpServerTool(Name = "finance_bills", Title = "Faturas de cartão", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Faturas de cartão de crédito (vencimento, fechamento, total, mínimo e situação), da mais recente para a mais antiga.")]
    public async Task<string> Bills(
        [Description("Máximo de itens, de 1 a 1000. Padrão: 200.")] int? limit = null,
        CancellationToken cancellationToken = default)
    {
        int max = ToolInput.Limit(limit);
        IReadOnlyList<FinanceBillDocument> bills = await _bills.GetAllAsync(cancellationToken).ConfigureAwait(false);
        List<BillResult> items = bills
            .OrderByDescending(b => b.DueDate, StringComparer.Ordinal)
            .Take(max)
            .Select(b => new BillResult(b.ProviderId, b.AccountId, b.DueDate, b.ClosingDate, b.Total, b.MinimumPayment, b.Status))
            .ToList();
        return McpJson.Write(ListResult<BillResult>.Of(items, bills.Count > max));
    }

    /// <summary>Investments.</summary>
    [McpServerTool(Name = "finance_investments", Title = "Investimentos", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Investimentos com nome, tipo e saldo atual.")]
    public async Task<string> Investments(CancellationToken cancellationToken)
    {
        IReadOnlyList<FinanceInvestmentDocument> investments = await _investments.GetAllAsync(cancellationToken).ConfigureAwait(false);
        List<InvestmentResult> items = investments
            .OrderByDescending(i => i.Balance)
            .Select(i => new InvestmentResult(i.ProviderId, i.Name, i.Type, i.Balance))
            .ToList();
        return McpJson.Write(ListResult<InvestmentResult>.Of(items, false));
    }

    /// <summary>Daily balance snapshots.</summary>
    [McpServerTool(Name = "finance_daily", Title = "Saldo e patrimônio por dia", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Fotografia diária: saldo das contas, total investido, dívida de cartão e patrimônio líquido.")]
    public async Task<string> Daily(
        [Description("Dia inicial, yyyy-MM-dd. Padrão: 30 dias antes de to.")] string? from = null,
        [Description("Dia final, yyyy-MM-dd. Padrão: hoje.")] string? to = null,
        CancellationToken cancellationToken = default)
    {
        (string start, string end) = ToolInput.Range(from, to, _time);
        IReadOnlyList<FinanceDailyDocument> days = await _daily.GetRangeAsync(start, end, cancellationToken).ConfigureAwait(false);
        List<DailyResult> items = days.Select(d => new DailyResult(d.Day, d.TotalBalance, d.Invested, d.CardDebt, d.NetWorth)).ToList();
        return McpJson.Write(ListResult<DailyResult>.Of(items, false));
    }

    private sealed record AccountResult(
        string AccountId, string Institution, string Name, FinanceAccountKind Kind, string Currency, decimal Balance,
        decimal? CreditLimit, decimal? AvailableCredit, DateTimeOffset UpdatedAt);

    private sealed record TransactionResult(
        string TransactionId, string AccountId, string Date, decimal Amount, FinanceTransactionDirection Direction,
        string? Description, string? Merchant, string? Category, FinanceTransactionStatus Status, bool? DecryptError);

    private sealed record BillResult(string BillId, string AccountId, string DueDate, string? ClosingDate, decimal Total, decimal? MinimumPayment, FinanceBillStatus Status);

    private sealed record InvestmentResult(string InvestmentId, string Name, string? Type, decimal Balance);

    private sealed record DailyResult(string Day, decimal TotalBalance, decimal Invested, decimal CardDebt, decimal NetWorth);
}
