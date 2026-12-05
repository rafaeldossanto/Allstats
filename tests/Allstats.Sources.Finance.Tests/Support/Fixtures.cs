namespace Allstats.Sources.Finance.Tests.Support;

/// <summary>
/// Hand-written, fictitious Pluggy responses: invented bank, ids and amounts. Never a copy of a real answer.
/// </summary>
internal static class Fixtures
{
    public const string ItemId = "item-0001";
    public const string SecondItemId = "item-0002";

    public const string Checking = "acc-0001";
    public const string Savings = "acc-0002";
    public const string Card = "acc-0003";

    public static string Item(string status = "UPDATED", string? consentExpiresAt = null) => $$"""
        {
          "id": "item-0001",
          "connector": { "id": 1, "name": "Banco Exemplo" },
          "status": "{{status}}",
          "executionStatus": "SUCCESS",
          "lastUpdatedAt": "2026-12-01T09:00:00.000Z",
          "consentExpiresAt": {{(consentExpiresAt is null ? "null" : $"\"{consentExpiresAt}\"")}}
        }
        """;

    public const string Accounts = """
        {
          "results": [
            { "id": "acc-0001", "itemId": "item-0001", "type": "BANK", "subtype": "CHECKING_ACCOUNT",
              "name": "Conta Exemplo", "balance": 1500.50, "currencyCode": "BRL",
              "bankData": { "transferNumber": "999/0001/12345-6" } },
            { "id": "acc-0002", "itemId": "item-0001", "type": "BANK", "subtype": "SAVINGS_ACCOUNT",
              "name": "Poupança Exemplo", "balance": 2000.00, "currencyCode": "BRL" },
            { "id": "acc-0003", "itemId": "item-0001", "type": "CREDIT", "subtype": "CREDIT_CARD",
              "name": "Cartão Exemplo", "balance": 800.25, "currencyCode": "BRL",
              "creditData": { "creditLimit": 5000.00, "availableCreditLimit": 4199.75 } }
          ],
          "page": 1, "total": 3, "totalPages": 1
        }
        """;

    public const string CheckingTransactions = """
        {
          "results": [
            { "id": "tx-0001", "accountId": "acc-0001", "date": "2026-11-30T12:00:00.000Z",
              "description": "Compra Exemplo", "type": "DEBIT", "amount": -50.00, "category": "Shopping", "status": "POSTED" },
            { "id": "tx-0002", "accountId": "acc-0001", "date": "2026-12-01T00:00:00.000Z",
              "description": "Salário Exemplo", "type": "CREDIT", "amount": 3000.00, "category": "Income", "status": "POSTED" }
          ],
          "next": null
        }
        """;

    public const string CardTransactions = """
        {
          "results": [
            { "id": "tx-0101", "accountId": "acc-0003", "date": "2026-11-20T15:00:00.000Z",
              "description": "Loja Exemplo", "type": "DEBIT", "amount": 120.40, "category": "Shopping", "status": "PENDING",
              "merchant": { "name": "Loja Exemplo Ltda" } },
            { "id": "tx-0102", "accountId": "acc-0003", "date": "2026-11-25T15:00:00.000Z",
              "description": "Pagamento Exemplo", "type": "CREDIT", "amount": -300.00, "category": "Credit card payment", "status": "POSTED" }
          ],
          "next": null
        }
        """;

    public const string EmptyCursorPage = """{ "results": [], "next": null }""";

    public const string Bills = """
        {
          "results": [
            { "id": "bill-0001", "dueDate": "2026-12-10", "billClosingDate": "2026-12-03T00:00:00.000Z",
              "totalAmount": 800.25, "minimumPaymentAmount": 120.04 },
            { "id": "bill-0000", "dueDate": "2026-11-10T00:00:00.000Z", "billClosingDate": "2026-11-03T00:00:00.000Z",
              "totalAmount": 640.10 }
          ],
          "page": 1, "total": 2, "totalPages": 1
        }
        """;

    public const string Investments = """
        {
          "results": [
            { "id": "inv-0001", "itemId": "item-0001", "type": "FIXED_INCOME", "subtype": "CDB",
              "name": "CDB Exemplo", "balance": 10000.00, "status": "ACTIVE" },
            { "id": "inv-0002", "itemId": "item-0001", "type": "MUTUAL_FUND",
              "name": "Fundo Exemplo", "balance": 55.00, "status": "TOTAL_WITHDRAWAL" }
          ],
          "page": 1, "total": 2, "totalPages": 1
        }
        """;

    public const string EmptyPage = """{ "results": [], "page": 1, "total": 0, "totalPages": 1 }""";
}
