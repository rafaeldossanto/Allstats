namespace Allstats.Core.Overview;

/// <summary>
/// Pluggy's transaction categories (English) and what they are called on screen (Portuguese), plus the two categories the
/// spending rules care about. The table is the Wallet app's (<c>categories.dart</c>): a dictionary of the provider's taxonomy,
/// not screen copy. An unknown category is shown as it came.
/// </summary>
public static class FinanceCategories
{
    /// <summary>The label of spending without a category.</summary>
    public const string Uncategorized = "Sem categoria";

    private const string CardPayment = "credit card payment";
    private const string OwnTransfer = "same person transfer";
    private const string WalletUncategorized = "UNCATEGORIZED";

    private static readonly Dictionary<string, string> Labels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["income"] = "Renda",
        ["salary"] = "Salário",
        ["retirement"] = "Aposentadoria",
        ["entrepreneurial activities"] = "Atividade empresarial",
        ["government aid"] = "Auxílio do governo",
        ["non-recurring income"] = "Renda extra",
        ["loans and financing"] = "Empréstimos e financiamentos",
        ["loans"] = "Empréstimos",
        ["financing"] = "Financiamentos",
        ["investments"] = "Investimentos",
        ["interest"] = "Rendimentos",
        ["transfers"] = "Transferências",
        ["transfer - pix"] = "Pix",
        [OwnTransfer] = "Entre minhas contas",
        [CardPayment] = "Pagamento de cartão",
        ["legal obligations"] = "Obrigações legais",
        ["services"] = "Serviços",
        ["telecommunications"] = "Telefone e internet",
        ["internet"] = "Internet",
        ["mobile"] = "Celular",
        ["tv"] = "TV",
        ["education"] = "Educação",
        ["online courses"] = "Cursos online",
        ["university"] = "Faculdade",
        ["school"] = "Escola",
        ["wellness and fitness"] = "Bem-estar",
        ["wellness"] = "Bem-estar",
        ["gyms and fitness centers"] = "Academia",
        ["sports practice"] = "Esportes",
        ["leisure"] = "Lazer",
        ["entertainment"] = "Entretenimento",
        ["tickets"] = "Ingressos",
        ["video streaming"] = "Streaming de vídeo",
        ["music streaming"] = "Streaming de música",
        ["gaming"] = "Jogos",
        ["shopping"] = "Compras",
        ["online shopping"] = "Compras online",
        ["electronics"] = "Eletrônicos",
        ["pet supplies and vet"] = "Pets",
        ["clothing"] = "Roupas",
        ["kids and toys"] = "Infantil",
        ["bookstore"] = "Livraria",
        ["office supplies"] = "Papelaria",
        ["digital services"] = "Serviços digitais",
        ["food and drinks"] = "Alimentação",
        ["groceries"] = "Mercado",
        ["eating out"] = "Restaurantes",
        ["food delivery"] = "Delivery",
        ["travel"] = "Viagem",
        ["airport and airlines"] = "Passagens aéreas",
        ["accommodation"] = "Hospedagem",
        ["mileage programs"] = "Milhas",
        ["bus tickets"] = "Passagens de ônibus",
        ["donations"] = "Doações",
        ["gambling"] = "Apostas",
        ["lottery"] = "Loteria",
        ["online bet"] = "Apostas online",
        ["taxes"] = "Impostos",
        ["income taxes"] = "Imposto de renda",
        ["taxes on investments"] = "Impostos sobre investimentos",
        ["tax on financial operations"] = "IOF",
        ["bank fees"] = "Tarifas bancárias",
        ["account fees"] = "Tarifas de conta",
        ["wire transfer fees"] = "Tarifas de transferência",
        ["credit card fees"] = "Tarifas do cartão",
        ["late payment and overdraft costs"] = "Juros e multas",
        ["housing"] = "Moradia",
        ["rent"] = "Aluguel",
        ["utilities"] = "Contas da casa",
        ["water"] = "Água",
        ["electricity"] = "Luz",
        ["gas"] = "Gás",
        ["urban land and building tax"] = "IPTU",
        ["healthcare"] = "Saúde",
        ["dentist"] = "Dentista",
        ["pharmacy"] = "Farmácia",
        ["optometry"] = "Ótica",
        ["hospital clinics and labs"] = "Clínicas e exames",
        ["transportation"] = "Transporte",
        ["taxi and ride-hailing"] = "Táxi e apps",
        ["public transportation"] = "Transporte público",
        ["car rental"] = "Aluguel de carro",
        ["bicycle"] = "Bicicleta",
        ["automotive"] = "Automóvel",
        ["gas stations"] = "Combustível",
        ["parking"] = "Estacionamento",
        ["tolls and in vehicle payment"] = "Pedágio",
        ["vehicle ownership taxes and fees"] = "IPVA e taxas",
        ["vehicle maintenance"] = "Manutenção do carro",
        ["traffic tickets"] = "Multas de trânsito",
        ["insurance"] = "Seguros",
        ["life insurance"] = "Seguro de vida",
        ["home insurance"] = "Seguro residencial",
        ["health insurance"] = "Plano de saúde",
        ["vehicle insurance"] = "Seguro do carro",
        ["other"] = "Outros",
    };

    /// <summary>Every category the table knows, Pluggy's name (English) to the Portuguese label.</summary>
    public static IReadOnlyDictionary<string, string> KnownLabels => Labels;

    /// <summary>
    /// The Portuguese label of a Pluggy category: <see cref="Uncategorized"/> when it is missing, blank or the Wallet's
    /// <c>UNCATEGORIZED</c>; the translation when the table has it (case ignored); otherwise the category as it came.
    /// </summary>
    public static string Label(string? category)
    {
        if (string.IsNullOrWhiteSpace(category) || string.Equals(category, WalletUncategorized, StringComparison.OrdinalIgnoreCase))
        {
            return Uncategorized;
        }

        string key = category.Trim();
        return Labels.TryGetValue(key, out string? label) ? label : key;
    }

    /// <summary>
    /// Paying a card bill (<c>Credit card payment</c>), from the bank account or as the card shows it. The purchases are
    /// already counted on the card, so it is never spending.
    /// </summary>
    public static bool IsCardPayment(string? category) =>
        string.Equals(category?.Trim(), CardPayment, StringComparison.OrdinalIgnoreCase);

    /// <summary>A transfer between the owner's own accounts (<c>Same person transfer</c>): money that did not leave the owner.</summary>
    public static bool IsOwnTransfer(string? category) =>
        string.Equals(category?.Trim(), OwnTransfer, StringComparison.OrdinalIgnoreCase);
}
