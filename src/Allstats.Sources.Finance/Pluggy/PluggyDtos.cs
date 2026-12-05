namespace Allstats.Sources.Finance.Pluggy;

// Pluggy's JSON, trimmed to the fields Allstats uses (shapes follow the Wallet's PluggyDtos and Pluggy's public SDK
// types). Numbers are decimal, read from the exact digits Pluggy sent. Dates go through PluggyDateConverter.
// None of this leaves the assembly.

internal sealed record PluggyAuthRequest(string ClientId, string ClientSecret, bool NonExpiring);

internal sealed record PluggyAuthResponse(string? ApiKey);

internal sealed record PluggyPage<T>(IReadOnlyList<T>? Results, int? Page, int? Total, int? TotalPages);

internal sealed record PluggyCursorPage<T>(IReadOnlyList<T>? Results, string? Next);

internal sealed record PluggyConnector(int? Id, string? Name);

internal sealed record PluggyItem(
    string? Id,
    PluggyConnector? Connector,
    string? Status,
    string? ExecutionStatus,
    DateTimeOffset? LastUpdatedAt,
    DateTimeOffset? ConsentExpiresAt);

internal sealed record PluggyCreditData(decimal? CreditLimit, decimal? AvailableCreditLimit);

/// <summary>Only the transfer number is read: it starts with the bank's COMPE code (see <see cref="MeuPluggyInstitutions"/>).</summary>
internal sealed record PluggyBankData(string? TransferNumber);

internal sealed record PluggyAccount(
    string? Id,
    string? ItemId,
    string? Type,
    string? Subtype,
    string? Name,
    string? MarketingName,
    decimal? Balance,
    string? CurrencyCode,
    PluggyCreditData? CreditData,
    PluggyBankData? BankData);

internal sealed record PluggyMerchant(string? Name, string? BusinessName);

internal sealed record PluggyTransaction(
    string? Id,
    string? AccountId,
    DateTimeOffset? Date,
    string? Description,
    string? Type,
    decimal? Amount,
    string? Category,
    string? Status,
    PluggyMerchant? Merchant);

internal sealed record PluggyBill(
    string? Id,
    DateTimeOffset? DueDate,
    DateTimeOffset? BillClosingDate,
    decimal? TotalAmount,
    decimal? MinimumPaymentAmount);

internal sealed record PluggyInvestment(
    string? Id,
    string? ItemId,
    string? Type,
    string? Subtype,
    string? Name,
    decimal? Balance,
    string? Status);
