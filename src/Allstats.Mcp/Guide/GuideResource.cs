using System.ComponentModel;
using System.Text;
using Allstats.Core.Overview;
using ModelContextProtocol.Server;

namespace Allstats.Mcp.Guide;

/// <summary>The data dictionary: what each area holds, its units and rules, and the category table.</summary>
[McpServerResourceType]
public sealed class GuideResource
{
    /// <summary>The resource's address.</summary>
    public const string Uri = "allstats://guia";

    private static readonly Lazy<string> Text = new(Build);

    /// <summary>The guide, as Markdown.</summary>
    [McpServerResource(UriTemplate = Uri, Name = "guia", Title = "Guia dos dados do Allstats", MimeType = "text/markdown")]
    [Description("O que cada área guarda, unidades, datas e fuso, a regra de gasto, a dívida de sono, os limites das respostas e a tabela de categorias.")]
    public static string Guide() => Text.Value;

    private static string Build()
    {
        using Stream stream = typeof(GuideResource).Assembly.GetManifestResourceStream("Allstats.Mcp.Guide.guia.md")
            ?? throw new InvalidOperationException("The guide is not embedded.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var builder = new StringBuilder(reader.ReadToEnd().TrimEnd());
        builder.Append("\n\n## Categorias\n\nComo a Pluggy manda (maiúsculas não importam) e como o app mostra.\n\n| Pluggy | Em português |\n|---|---|\n");
        foreach ((string category, string label) in FinanceCategories.KnownLabels.OrderBy(p => p.Value, StringComparer.Ordinal).ThenBy(p => p.Key, StringComparer.Ordinal))
        {
            builder.Append("| ").Append(category).Append(" | ").Append(label).Append(" |\n");
        }

        builder.Append("| (vazia) | ").Append(FinanceCategories.Uncategorized).Append(" |\n");
        return builder.ToString();
    }
}
