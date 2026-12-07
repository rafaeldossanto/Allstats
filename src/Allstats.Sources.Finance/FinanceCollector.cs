using Allstats.Core.Collection;
using Allstats.Data.Documents;
using Allstats.Data.Repositories;
using Allstats.Sources.Finance.Pluggy;

namespace Allstats.Sources.Finance;

/// <summary>
/// Reads finance from Pluggy and writes it to MongoDB. For each Item ID in the settings it reads the item and its accounts,
/// the transactions since the last successful collection (with <see cref="Overlap"/> of overlap; <see cref="FirstRunDays"/>
/// the first time, or for an item never seen), the card bills and the investments, and upserts everything. At the end it
/// stores the day's picture in <c>finance_daily</c>.
/// <para>
/// Window reconciliation: Pluggy may delete a transaction and recreate it with another id, so after an account's window was
/// read in full the stored transactions of that window that did not come back are deleted (<see cref="ReconcilableTo"/>
/// explains the edge). It happens only when the item is <c>Ready</c> with a valid consent (not while Pluggy is updating it,
/// not when it needs the user), only when the read finished without failure and returned something, and never outside the
/// window or on another account.
/// </para>
/// <para>
/// An item that needs the user (login, consent) or is outdated still has what it returned written, and the collection ends
/// with <see cref="CollectorErrorKind.ProviderError"/>. Messages are fixed text: no id, amount or description.
/// </para>
/// </summary>
internal sealed class FinanceCollector : ICollector
{
    /// <summary>How far back the transaction window starts before the last successful collection.</summary>
    public static readonly TimeSpan Overlap = TimeSpan.FromDays(30);

    /// <summary>How many days the first collection of an item reads.</summary>
    public const int FirstRunDays = 365;

    private readonly PluggyClient _client;
    private readonly IFinanceAccountRepository _accounts;
    private readonly IFinanceTransactionRepository _transactions;
    private readonly IFinanceBillRepository _bills;
    private readonly IFinanceInvestmentRepository _investments;
    private readonly IFinanceDailyRepository _daily;
    private readonly ISyncRunStore _runs;

    /// <summary>Creates the collector.</summary>
    public FinanceCollector(
        PluggyClient client,
        IFinanceAccountRepository accounts,
        IFinanceTransactionRepository transactions,
        IFinanceBillRepository bills,
        IFinanceInvestmentRepository investments,
        IFinanceDailyRepository daily,
        ISyncRunStore runs)
    {
        _client = client;
        _accounts = accounts;
        _transactions = transactions;
        _bills = bills;
        _investments = investments;
        _daily = daily;
        _runs = runs;
    }

    /// <inheritdoc />
    public string SourceId => SourceIds.Finance;

    /// <inheritdoc />
    public TimeSpan DefaultInterval { get; } = SourceDefaults.Interval(SourceIds.Finance);

    /// <inheritdoc />
    public async Task<int> CollectAsync(CollectionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        List<string> itemIds = context.Settings.Finance.PluggyItemIds
            .Select(id => id?.Trim() ?? "")
            .Where(id => id.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (itemIds.Count == 0)
        {
            throw new CollectorException(CollectorErrorKind.NotConfigured, "Nenhum Item ID da Pluggy está configurado.");
        }

        _client.EnsureConfigured();

        DateTimeOffset readAt = context.Time.GetUtcNow();
        DateOnly today = DayKey.Parse(context.Today);
        DateTimeOffset? lastSuccess = await _runs.GetLastSuccessAsync(SourceIds.Finance, cancellationToken).ConfigureAwait(false);
        IReadOnlyList<FinanceAccountDocument> known = await _accounts.GetAllAsync(cancellationToken).ConfigureAwait(false);

        int written = 0;
        int needsRefresh = 0;
        int failed = 0;
        foreach (string itemId in itemIds)
        {
            bool itemKnown = known.Any(a => a.ItemId == itemId);
            DateOnly from = WindowStart(lastSuccess, itemKnown, today, context.Time);
            try
            {
                (int items, bool stale) = await CollectItemAsync(itemId, from, today, readAt, cancellationToken).ConfigureAwait(false);
                written += items;
                needsRefresh += stale ? 1 : 0;
            }
            catch (CollectorException ex) when (ex.Kind == CollectorErrorKind.ProviderError)
            {
                // One item failing on Pluggy's side must not stop the others; it is reported at the end.
                failed++;
            }
        }

        written += await WriteDailyAsync(context.Today, itemIds, cancellationToken).ConfigureAwait(false);

        if (needsRefresh > 0)
        {
            throw new CollectorException(CollectorErrorKind.ProviderError, "A conexão com o banco precisa ser atualizada no Meu Pluggy.");
        }

        if (failed > 0)
        {
            throw new CollectorException(CollectorErrorKind.ProviderError, "Não foi possível ler uma das conexões com a Pluggy.");
        }

        return written;
    }

    /// <summary>
    /// The last day reconciliation may delete from. Pluggy filters by UTC timestamp and Allstats stores the Brazilian calendar day,
    /// so a purchase made in the evening of <paramref name="today"/> is stored on that day but belongs to the next UTC day and
    /// may not have been returned for a window ending today. Yesterday is the last day that is always fully inside the read.
    /// </summary>
    internal static DateOnly ReconcilableTo(DateOnly today) => today.AddDays(-1);

    private static DateOnly WindowStart(DateTimeOffset? lastSuccess, bool itemKnown, DateOnly today, TimeProvider time)
    {
        DateOnly floor = today.AddDays(-FirstRunDays);
        if (lastSuccess is null || !itemKnown)
        {
            return floor;
        }

        DateOnly from = DayKey.Parse(DayKey.Of(lastSuccess.Value, time)).AddDays(-(int)Overlap.TotalDays);
        return from < floor ? floor : from > today ? today : from;
    }

    private async Task<(int Written, bool NeedsRefresh)> CollectItemAsync(
        string itemId, DateOnly from, DateOnly today, DateTimeOffset readAt, CancellationToken cancellationToken)
    {
        PluggyItem item = await _client.GetItemAsync(itemId, cancellationToken).ConfigureAwait(false);
        PluggyItemState state = PluggyMapper.ToItemState(item.Status);
        bool needsRefresh = state is PluggyItemState.NeedsUserAction or PluggyItemState.Failed
            || (item.ConsentExpiresAt is { } expires && expires <= readAt);
        bool canReconcile = state == PluggyItemState.Ready && !needsRefresh;

        IReadOnlyList<PluggyAccount> pluggyAccounts = await _client.GetAccountsAsync(itemId, cancellationToken).ConfigureAwait(false);
        string institution = PluggyMapper.InstitutionOf(item, pluggyAccounts);
        List<FinanceAccountDocument> accounts = pluggyAccounts
            .Select(a => PluggyMapper.ToAccount(a, itemId, institution, readAt))
            .OfType<FinanceAccountDocument>()
            .ToList();

        int written = await _accounts.UpsertAsync(accounts, cancellationToken).ConfigureAwait(false);

        foreach (FinanceAccountDocument account in accounts)
        {
            IReadOnlyList<PluggyTransaction> pluggyTransactions =
                await _client.GetTransactionsAsync(account.ProviderId, from, today, cancellationToken).ConfigureAwait(false);
            List<FinanceTransactionData> transactions = pluggyTransactions
                .Select(t => PluggyMapper.ToTransaction(t, account.ProviderId, account.Kind))
                .OfType<FinanceTransactionData>()
                .ToList();
            written += await _transactions.UpsertAsync(transactions, cancellationToken).ConfigureAwait(false);

            // Only reached when the whole window was read: a failed read throws above and nothing is deleted.
            if (canReconcile && pluggyTransactions.Count > 0)
            {
                string[] keep = pluggyTransactions.Select(t => t.Id).Where(id => !string.IsNullOrEmpty(id)).Select(id => id!).Distinct(StringComparer.Ordinal).ToArray();
                DateOnly reconcileTo = ReconcilableTo(today);
                if (from <= reconcileTo)
                {
                    await _transactions
                        .DeleteMissingAsync(account.ProviderId, DayKey.ToText(from), DayKey.ToText(reconcileTo), keep, cancellationToken)
                        .ConfigureAwait(false);
                }
            }

            if (account.Kind == FinanceAccountKind.CreditCard)
            {
                IReadOnlyList<PluggyBill>? pluggyBills = await _client.GetBillsAsync(account.ProviderId, cancellationToken).ConfigureAwait(false);
                if (pluggyBills is not null)
                {
                    List<FinanceBillDocument> bills = pluggyBills
                        .Select(b => PluggyMapper.ToBill(b, account.ProviderId, today))
                        .OfType<FinanceBillDocument>()
                        .ToList();
                    written += await _bills.UpsertAsync(bills, cancellationToken).ConfigureAwait(false);
                }
            }
        }

        // A refused product (null) is left as it was: an empty list would look like "everything was withdrawn".
        IReadOnlyList<PluggyInvestment>? pluggyInvestments = await _client.GetInvestmentsAsync(itemId, cancellationToken).ConfigureAwait(false);
        if (pluggyInvestments is not null)
        {
            List<FinanceInvestmentDocument> investments = pluggyInvestments
                .Select(i => PluggyMapper.ToInvestment(i, itemId))
                .OfType<FinanceInvestmentDocument>()
                .ToList();
            written += await _investments.UpsertAsync(investments, cancellationToken).ConfigureAwait(false);
        }

        return (written, needsRefresh);
    }

    // Built from what is stored for the configured items, so an item that could not be refreshed keeps its last known
    // values in the picture instead of making net worth drop.
    private async Task<int> WriteDailyAsync(string day, IReadOnlyCollection<string> itemIds, CancellationToken cancellationToken)
    {
        var configured = new HashSet<string>(itemIds, StringComparer.Ordinal);
        List<FinanceAccountDocument> accounts = (await _accounts.GetAllAsync(cancellationToken).ConfigureAwait(false))
            .Where(a => configured.Contains(a.ItemId))
            .ToList();
        if (accounts.Count == 0)
        {
            return 0;
        }

        IEnumerable<FinanceInvestmentDocument> investments = (await _investments.GetAllAsync(cancellationToken).ConfigureAwait(false))
            .Where(i => configured.Contains(i.ItemId));
        return await _daily.UpsertAsync([FinanceSnapshot.Compute(day, accounts, investments)], cancellationToken).ConfigureAwait(false);
    }
}
