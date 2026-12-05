using System.Text.RegularExpressions;

namespace Allstats.Sources.Finance.Pluggy;

/// <summary>
/// The Meu Pluggy connector (id 200) stands for any bank the user has an account with, and its item says nothing about
/// which one. The bank shows in the item's accounts: <c>bankData.transferNumber</c> starts with the bank's COMPE code,
/// before the first slash (<c>237/1234/12345-6</c>). Cards carry no bank data. Pure: it reads nothing.
/// </summary>
internal static partial class MeuPluggyInstitutions
{
    /// <summary>The Pluggy connector id of Meu Pluggy.</summary>
    public const int ConnectorId = 200;

    private const string BankAccountType = "BANK";
    private const int MaxCodeDigits = 4;
    private const string Rico = "Rico Investimentos";

    // XP's two COMPE codes; Rico shares them and is told apart only by what the accounts are called.
    private static readonly int[] XpGroupCodes = [102, 348];

    private static readonly Dictionary<int, string> ByCode = new()
    {
        [260] = "Nubank",
        [237] = "Bradesco",
        [348] = "XP",
        [102] = "XP",
        [341] = "Itaú",
        [1] = "Banco do Brasil",
        [33] = "Santander",
        [104] = "Caixa",
        [77] = "Inter",
        [336] = "C6 Bank",
        [208] = "BTG Pactual",
        [323] = "Mercado Pago",
        [380] = "PicPay",
        [290] = "PagBank",
        [748] = "Sicredi",
        [756] = "Sicoob",
        [536] = "Neon",
        [41] = "Banrisul",
        [422] = "Safra",
        [623] = "Banco PAN",
        [318] = "Banco Bmg",
        [335] = "Banco Digio",
        [655] = "Banco BV",
    };

    /// <summary>
    /// The first bank account (in the order Pluggy sent) whose code is in the table decides. <c>null</c> when none is, and
    /// the item keeps the connector's own name.
    /// </summary>
    public static string? Resolve(IReadOnlyList<PluggyAccount> accounts)
    {
        foreach (PluggyAccount account in accounts)
        {
            if (account.Type != BankAccountType)
            {
                continue;
            }

            int? code = BankCodeOf(account.BankData);
            if (code is not null && ByCode.TryGetValue(code.Value, out string? name))
            {
                return XpGroupCodes.Contains(code.Value) && accounts.Any(IsCalledRico) ? Rico : name;
            }
        }

        return null;
    }

    // The digits before the first slash, as a number so 001 and 1 are the same bank.
    private static int? BankCodeOf(PluggyBankData? bankData)
    {
        string? transferNumber = bankData?.TransferNumber;
        if (transferNumber is null)
        {
            return null;
        }

        int slash = transferNumber.IndexOf('/', StringComparison.Ordinal);
        if (slash < 0)
        {
            return null;
        }

        string code = transferNumber[..slash].Trim();
        if (code.Length == 0 || code.Length > MaxCodeDigits || !code.All(char.IsAsciiDigit))
        {
            return null;
        }

        return int.Parse(code, System.Globalization.CultureInfo.InvariantCulture);
    }

    private static bool IsCalledRico(PluggyAccount account) =>
        (account.Name is not null && RicoWord().IsMatch(account.Name))
        || (account.MarketingName is not null && RicoWord().IsMatch(account.MarketingName));

    [GeneratedRegex(@"(?<![\p{L}\p{N}])rico(?![\p{L}\p{N}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RicoWord();
}
