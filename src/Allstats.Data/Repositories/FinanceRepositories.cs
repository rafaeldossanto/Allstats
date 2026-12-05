using Allstats.Core.Security;
using Allstats.Data.Documents;
using MongoDB.Driver;

namespace Allstats.Data.Repositories;

/// <summary>A transaction with plain text, as collectors write it and the Data layer reads it back. Never log it.</summary>
public sealed record FinanceTransactionData
{
    /// <summary>The provider's transaction id (unique key).</summary>
    public string ProviderId { get; init; } = "";

    /// <summary>The provider's account id.</summary>
    public string AccountId { get; init; } = "";

    /// <summary>Transaction day, <c>yyyy-MM-dd</c>.</summary>
    public string Date { get; init; } = "";

    /// <summary>Always positive; the sign is in <see cref="Direction"/>.</summary>
    public decimal Amount { get; init; }

    /// <summary>In or out.</summary>
    public FinanceTransactionDirection Direction { get; init; }

    /// <summary>Description. Stored encrypted.</summary>
    public string Description { get; init; } = "";

    /// <summary>Merchant name. Stored encrypted.</summary>
    public string? Merchant { get; init; }

    /// <summary>Category.</summary>
    public string? Category { get; init; }

    /// <summary>Settled or pending.</summary>
    public FinanceTransactionStatus Status { get; init; }
}

/// <summary>Accounts (<c>finance_accounts</c>).</summary>
public interface IFinanceAccountRepository
{
    /// <summary>Upserts by <c>providerId</c>. Returns the number of documents submitted.</summary>
    Task<int> UpsertAsync(IReadOnlyCollection<FinanceAccountDocument> accounts, CancellationToken cancellationToken = default);

    /// <summary>All accounts.</summary>
    Task<IReadOnlyList<FinanceAccountDocument>> GetAllAsync(CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="IFinanceAccountRepository" />
public sealed class FinanceAccountRepository : RepositoryBase<FinanceAccountDocument>, IFinanceAccountRepository
{
    /// <summary>Creates the repository.</summary>
    public FinanceAccountRepository(AllstatsDatabase database)
        : base(database, CollectionNames.FinanceAccounts)
    {
    }

    /// <inheritdoc />
    public Task<int> UpsertAsync(IReadOnlyCollection<FinanceAccountDocument> accounts, CancellationToken cancellationToken = default) =>
        UpsertManyAsync(accounts, d => Builders<FinanceAccountDocument>.Filter.Eq(x => x.ProviderId, d.ProviderId), cancellationToken);

    /// <inheritdoc />
    public async Task<IReadOnlyList<FinanceAccountDocument>> GetAllAsync(CancellationToken cancellationToken = default) =>
        await Collection.Find(FilterDefinition<FinanceAccountDocument>.Empty).ToListAsync(cancellationToken).ConfigureAwait(false);
}

/// <summary>Transactions (<c>finance_transactions</c>), with description and merchant encrypted at this boundary.</summary>
public interface IFinanceTransactionRepository
{
    /// <summary>
    /// Encrypts and upserts by <c>providerId</c>. Returns the number submitted.
    /// The amount must not be negative: use <see cref="FinanceTransactionData.Direction"/> for the sign.
    /// </summary>
    Task<int> UpsertAsync(IReadOnlyCollection<FinanceTransactionData> transactions, CancellationToken cancellationToken = default);

    /// <summary>Money-out transactions from <paramref name="fromDay"/> to <paramref name="toDay"/> (both included), still encrypted.</summary>
    Task<IReadOnlyList<FinanceTransactionDocument>> GetOutflowsAsync(string fromDay, string toDay, CancellationToken cancellationToken = default);

    /// <summary>Every transaction of a day range (both included), in both directions, still encrypted.</summary>
    Task<IReadOnlyList<FinanceTransactionDocument>> GetDocumentsAsync(string fromDay, string toDay, CancellationToken cancellationToken = default);

    /// <summary>All transactions of a day range (both included), decrypted.</summary>
    Task<IReadOnlyList<FinanceTransactionData>> GetRangeAsync(string fromDay, string toDay, CancellationToken cancellationToken = default);

    /// <summary>
    /// Window reconciliation: deletes the transactions of <paramref name="accountId"/> dated from <paramref name="fromDay"/> to
    /// <paramref name="toDay"/> (both included) whose id is not in <paramref name="keepProviderIds"/>. Pluggy can delete a
    /// transaction and recreate it with another id, so a window that was read in full is the truth for that window; anything
    /// outside it, and every other account, is untouched. Returns how many were deleted. Call it only after the whole window
    /// was read without failure.
    /// </summary>
    Task<long> DeleteMissingAsync(
        string accountId,
        string fromDay,
        string toDay,
        IReadOnlyCollection<string> keepProviderIds,
        CancellationToken cancellationToken = default);

    /// <summary>Decrypts a stored transaction.</summary>
    FinanceTransactionData Decrypt(FinanceTransactionDocument document);
}

/// <inheritdoc cref="IFinanceTransactionRepository" />
public sealed class FinanceTransactionRepository : RepositoryBase<FinanceTransactionDocument>, IFinanceTransactionRepository
{
    /// <summary>Encryption context of the description field.</summary>
    public const string DescriptionContext = "finance_transactions.description";

    /// <summary>Encryption context of the merchant field.</summary>
    public const string MerchantContext = "finance_transactions.merchant";

    private readonly IFieldProtector _protector;

    /// <summary>Creates the repository.</summary>
    public FinanceTransactionRepository(AllstatsDatabase database, IFieldProtector protector)
        : base(database, CollectionNames.FinanceTransactions)
    {
        _protector = protector;
    }

    /// <inheritdoc />
    public Task<int> UpsertAsync(IReadOnlyCollection<FinanceTransactionData> transactions, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(transactions);
        if (transactions.Any(t => t.Amount < 0))
        {
            throw new ArgumentException("Transaction amounts must be positive; use Direction for the sign.", nameof(transactions));
        }

        List<FinanceTransactionDocument> documents = transactions.Select(Encrypt).ToList();
        return UpsertManyAsync(documents, d => Builders<FinanceTransactionDocument>.Filter.Eq(x => x.ProviderId, d.ProviderId), cancellationToken);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<FinanceTransactionDocument>> GetOutflowsAsync(string fromDay, string toDay, CancellationToken cancellationToken = default)
    {
        FilterDefinitionBuilder<FinanceTransactionDocument> f = Builders<FinanceTransactionDocument>.Filter;
        return await Collection
            .Find(f.And(f.Eq(x => x.Direction, FinanceTransactionDirection.Out), f.Gte(x => x.Date, fromDay), f.Lte(x => x.Date, toDay)))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<FinanceTransactionDocument>> GetDocumentsAsync(string fromDay, string toDay, CancellationToken cancellationToken = default)
    {
        FilterDefinitionBuilder<FinanceTransactionDocument> f = Builders<FinanceTransactionDocument>.Filter;
        return await Collection
            .Find(f.And(f.Gte(x => x.Date, fromDay), f.Lte(x => x.Date, toDay)))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<long> DeleteMissingAsync(
        string accountId,
        string fromDay,
        string toDay,
        IReadOnlyCollection<string> keepProviderIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(accountId);
        ArgumentNullException.ThrowIfNull(keepProviderIds);
        FilterDefinitionBuilder<FinanceTransactionDocument> f = Builders<FinanceTransactionDocument>.Filter;
        DeleteResult result = await Collection
            .DeleteManyAsync(
                f.And(
                    f.Eq(x => x.AccountId, accountId),
                    f.Gte(x => x.Date, fromDay),
                    f.Lte(x => x.Date, toDay),
                    f.Nin(x => x.ProviderId, keepProviderIds)),
                cancellationToken)
            .ConfigureAwait(false);
        return result.DeletedCount;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<FinanceTransactionData>> GetRangeAsync(string fromDay, string toDay, CancellationToken cancellationToken = default)
    {
        FilterDefinitionBuilder<FinanceTransactionDocument> f = Builders<FinanceTransactionDocument>.Filter;
        List<FinanceTransactionDocument> documents = await Collection
            .Find(f.And(f.Gte(x => x.Date, fromDay), f.Lte(x => x.Date, toDay)))
            .SortBy(x => x.Date)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return documents.Select(Decrypt).ToList();
    }

    /// <inheritdoc />
    public FinanceTransactionData Decrypt(FinanceTransactionDocument document) => new()
    {
        ProviderId = document.ProviderId,
        AccountId = document.AccountId,
        Date = document.Date,
        Amount = document.Amount,
        Direction = document.Direction,
        Description = _protector.Unprotect(document.DescriptionCipher, DescriptionContext),
        Merchant = document.MerchantCipher is null ? null : _protector.Unprotect(document.MerchantCipher, MerchantContext),
        Category = document.Category,
        Status = document.Status,
    };

    private FinanceTransactionDocument Encrypt(FinanceTransactionData data) => new()
    {
        ProviderId = data.ProviderId,
        AccountId = data.AccountId,
        Date = data.Date,
        Amount = data.Amount,
        Direction = data.Direction,
        DescriptionCipher = _protector.Protect(data.Description, DescriptionContext),
        MerchantCipher = data.Merchant is null ? null : _protector.Protect(data.Merchant, MerchantContext),
        Category = data.Category,
        Status = data.Status,
    };
}

/// <summary>Card bills (<c>finance_bills</c>).</summary>
public interface IFinanceBillRepository
{
    /// <summary>Upserts by <c>providerId</c>. Returns the number submitted.</summary>
    Task<int> UpsertAsync(IReadOnlyCollection<FinanceBillDocument> bills, CancellationToken cancellationToken = default);

    /// <summary>Every bill of every card, soonest due date first.</summary>
    Task<IReadOnlyList<FinanceBillDocument>> GetAllAsync(CancellationToken cancellationToken = default);

    /// <summary>Bills not paid with a due date from <paramref name="fromDay"/> to <paramref name="toDay"/> (both included), soonest first.</summary>
    Task<IReadOnlyList<FinanceBillDocument>> GetUnpaidDueBetweenAsync(string fromDay, string toDay, CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="IFinanceBillRepository" />
public sealed class FinanceBillRepository : RepositoryBase<FinanceBillDocument>, IFinanceBillRepository
{
    /// <summary>Creates the repository.</summary>
    public FinanceBillRepository(AllstatsDatabase database)
        : base(database, CollectionNames.FinanceBills)
    {
    }

    /// <inheritdoc />
    public Task<int> UpsertAsync(IReadOnlyCollection<FinanceBillDocument> bills, CancellationToken cancellationToken = default) =>
        UpsertManyAsync(bills, d => Builders<FinanceBillDocument>.Filter.Eq(x => x.ProviderId, d.ProviderId), cancellationToken);

    /// <inheritdoc />
    public async Task<IReadOnlyList<FinanceBillDocument>> GetAllAsync(CancellationToken cancellationToken = default) =>
        await Collection.Find(FilterDefinition<FinanceBillDocument>.Empty).SortBy(x => x.DueDate).ToListAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public async Task<IReadOnlyList<FinanceBillDocument>> GetUnpaidDueBetweenAsync(string fromDay, string toDay, CancellationToken cancellationToken = default)
    {
        FilterDefinitionBuilder<FinanceBillDocument> f = Builders<FinanceBillDocument>.Filter;
        return await Collection
            .Find(f.And(f.Ne(x => x.Status, FinanceBillStatus.Paid), f.Gte(x => x.DueDate, fromDay), f.Lte(x => x.DueDate, toDay)))
            .SortBy(x => x.DueDate)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>Investments (<c>finance_investments</c>).</summary>
public interface IFinanceInvestmentRepository
{
    /// <summary>Upserts by <c>providerId</c>. Returns the number submitted.</summary>
    Task<int> UpsertAsync(IReadOnlyCollection<FinanceInvestmentDocument> investments, CancellationToken cancellationToken = default);

    /// <summary>All investments.</summary>
    Task<IReadOnlyList<FinanceInvestmentDocument>> GetAllAsync(CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="IFinanceInvestmentRepository" />
public sealed class FinanceInvestmentRepository : RepositoryBase<FinanceInvestmentDocument>, IFinanceInvestmentRepository
{
    /// <summary>Creates the repository.</summary>
    public FinanceInvestmentRepository(AllstatsDatabase database)
        : base(database, CollectionNames.FinanceInvestments)
    {
    }

    /// <inheritdoc />
    public Task<int> UpsertAsync(IReadOnlyCollection<FinanceInvestmentDocument> investments, CancellationToken cancellationToken = default) =>
        UpsertManyAsync(investments, d => Builders<FinanceInvestmentDocument>.Filter.Eq(x => x.ProviderId, d.ProviderId), cancellationToken);

    /// <inheritdoc />
    public async Task<IReadOnlyList<FinanceInvestmentDocument>> GetAllAsync(CancellationToken cancellationToken = default) =>
        await Collection.Find(FilterDefinition<FinanceInvestmentDocument>.Empty).ToListAsync(cancellationToken).ConfigureAwait(false);
}

/// <summary>Daily snapshots (<c>finance_daily</c>).</summary>
public interface IFinanceDailyRepository
{
    /// <summary>Upserts by <c>day</c>. Returns the number submitted.</summary>
    Task<int> UpsertAsync(IReadOnlyCollection<FinanceDailyDocument> days, CancellationToken cancellationToken = default);

    /// <summary>Snapshots from <paramref name="fromDay"/> to <paramref name="toDay"/> (both included), ascending.</summary>
    Task<IReadOnlyList<FinanceDailyDocument>> GetRangeAsync(string fromDay, string toDay, CancellationToken cancellationToken = default);

    /// <summary>The newest snapshot on or before <paramref name="day"/>, or <c>null</c>.</summary>
    Task<FinanceDailyDocument?> GetLatestAsync(string day, CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="IFinanceDailyRepository" />
public sealed class FinanceDailyRepository : RepositoryBase<FinanceDailyDocument>, IFinanceDailyRepository
{
    /// <summary>Creates the repository.</summary>
    public FinanceDailyRepository(AllstatsDatabase database)
        : base(database, CollectionNames.FinanceDaily)
    {
    }

    /// <inheritdoc />
    public Task<int> UpsertAsync(IReadOnlyCollection<FinanceDailyDocument> days, CancellationToken cancellationToken = default) =>
        UpsertManyAsync(days, d => Builders<FinanceDailyDocument>.Filter.Eq(x => x.Day, d.Day), cancellationToken);

    /// <inheritdoc />
    public async Task<IReadOnlyList<FinanceDailyDocument>> GetRangeAsync(string fromDay, string toDay, CancellationToken cancellationToken = default)
    {
        FilterDefinitionBuilder<FinanceDailyDocument> f = Builders<FinanceDailyDocument>.Filter;
        return await Collection.Find(f.And(f.Gte(x => x.Day, fromDay), f.Lte(x => x.Day, toDay)))
            .SortBy(x => x.Day).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<FinanceDailyDocument?> GetLatestAsync(string day, CancellationToken cancellationToken = default) =>
        await Collection.Find(Builders<FinanceDailyDocument>.Filter.Lte(x => x.Day, day))
            .SortByDescending(x => x.Day).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
}
