using System.ComponentModel;
using System.Globalization;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace Allstats.Mcp.Guide;

/// <summary>
/// Ready-made questions: each one tells the assistant which tools to call and how to answer. They hold no data; the data comes
/// from the tool calls they lead to.
/// </summary>
[McpServerPromptType]
public sealed class Prompts
{
    private const string Closing =
        " Responda em português, direto ao ponto, com números arredondados e datas no formato dd/mm. " +
        "Se allstats_status mostrar uma fonte atrasada ou com erro, avise que aquela parte pode estar desatualizada. Não invente dados que as ferramentas não trouxeram.";

    /// <summary>How things are today.</summary>
    [McpServerPrompt(Name = "resumo_do_dia", Title = "Resumo do dia")]
    [Description("Como estão as finanças, a IA, os sites, a saúde e os treinos hoje, com os avisos e o que vem por aí.")]
    public static string Today() =>
        "Faça um resumo do meu dia com o Allstats. Chame allstats_overview e, se houver avisos, explique cada um com base em allstats_alerts. " +
        "Organize em: o que pede atenção agora, dinheiro, IA, saúde e sono, treinos e próximos dias." + Closing;

    /// <summary>The last seven days.</summary>
    [McpServerPrompt(Name = "revisao_semanal", Title = "Revisão da semana")]
    [Description("Os últimos 7 dias contra os 7 anteriores: gastos, uso de IA, saúde, sono e treinos.")]
    public static string Week() =>
        "Faça a revisão da minha última semana (os últimos 7 dias, hoje incluído) contra os 7 dias anteriores. Use: " +
        "finance_spending (group_by category, com compare) para os gastos; ai_usage_summary (group_by provider) para a IA; " +
        "health_summary e health_sleep para saúde e sono; strava_totals para os treinos; allstats_agenda (days 7) para a semana que vem. " +
        "Destaque o que mudou mais, o que melhorou e o que piorou, e termine com até três sugestões práticas." + Closing;

    /// <summary>One month of money.</summary>
    [McpServerPrompt(Name = "revisao_financeira", Title = "Revisão financeira do mês")]
    [Description("Um mês de finanças: gastos por categoria e por estabelecimento, entradas e sobra, assinaturas e faturas.")]
    public static string Finances(
        [Description("O mês, yyyy-MM. Padrão: o mês atual.")] string? month = null)
    {
        string? checkedMonth = month is null ? null : CheckedMonth(month);
        string which = checkedMonth is null ? "do mês atual (até hoje)" : $"do mês {checkedMonth}";
        string arg = checkedMonth is null ? "" : $" com month {checkedMonth}";
        return $"Faça a revisão financeira {which}. Use finance_spending{arg} agrupado por category e depois por merchant (compare ligado), " +
            "finance_cashflow para entradas, gastos e sobra dos últimos meses, finance_recurring para assinaturas e cobranças fixas, e finance_overview para cartões e próximas faturas. " +
            "Mostre: total gasto contra o período anterior, as categorias e estabelecimentos que mais pesaram e mais cresceram, quanto sobrou, as assinaturas ativas com o custo mensal, " +
            "e as faturas que vencem. Termine com onde dá para economizar." + Closing;
    }

    /// <summary>Health and training.</summary>
    [McpServerPrompt(Name = "checkup_de_saude", Title = "Checkup de saúde e treinos")]
    [Description("Saúde, sono e treinos de um período contra o anterior.")]
    public static string Health(
        [Description("Quantos dias olhar para trás, de 7 a 90. Padrão: 30.")] string? days = null)
    {
        int count = 30;
        if (days is not null && (!int.TryParse(days, NumberStyles.None, CultureInfo.InvariantCulture, out count) || count is < 7 or > 90))
        {
            throw new McpException("O argumento days precisa ser um número de 7 a 90.");
        }

        return $"Faça um checkup da minha saúde nos últimos {count} dias contra os {count} anteriores. Calcule from como {count - 1} dias antes de hoje e use: " +
            "health_summary (passos, minutos ativos, frequência cardíaca de repouso, VFC, SpO2, peso, distância), health_sleep (duração, fases, horários, dívida de sono) " +
            "e strava_totals e strava_training para os treinos. Aponte tendências, o que está fora do habitual e o que vale observar. Não é um diagnóstico médico." + Closing;
    }

    /// <summary>AI use.</summary>
    [McpServerPrompt(Name = "uso_de_ia", Title = "Uso de IA e limites")]
    [Description("Quanto uso cada IA, como estão os limites agora e quanto custa cada milhão de tokens.")]
    public static string Ai() =>
        "Analise meu uso de IA. Use ai_overview para os limites de agora, quando reiniciam, o plano e o custo por milhão de tokens; " +
        "ai_usage_summary com group_by provider para os últimos 30 dias contra os 30 anteriores, e com group_by weekday para os dias em que mais uso. " +
        "Diga se algum limite está perto do fim, quando reinicia, e se o plano compensa pelo custo por milhão." + Closing;

    private static string CheckedMonth(string month)
    {
        if (!DateOnly.TryParseExact(month.Trim() + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly first))
        {
            throw new McpException("O argumento month precisa estar no formato yyyy-MM.");
        }

        return first.ToString("yyyy-MM", CultureInfo.InvariantCulture);
    }
}
