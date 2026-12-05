using Allstats.App.Formatting;
using Allstats.Core.Collection;
using Allstats.Core.Config;

namespace Allstats.App.ViewModels;

/// <summary>What the status pill of an area looks like.</summary>
public enum AreaStatusKind
{
    /// <summary>Up to date.</summary>
    Ok,

    /// <summary>Collecting now, or waiting for the first collection.</summary>
    Running,

    /// <summary>The source still needs configuration.</summary>
    NotConfigured,

    /// <summary>The last collection failed.</summary>
    Error,

    /// <summary>Switched off.</summary>
    Disabled,

    /// <summary>Demonstration mode: synthetic data.</summary>
    Demo,
}

/// <summary>The state of an area, ready to show.</summary>
/// <param name="Kind">The look of the pill.</param>
/// <param name="Text">The text, in Portuguese. Only ever the scheduler's safe message, never data.</param>
/// <param name="OffersSettings">Whether the pill links to Settings ("não configurado").</param>
public sealed record AreaStatus(AreaStatusKind Kind, string Text, bool OffersSettings = false)
{
    /// <summary>Text of a source that no collector reported yet.</summary>
    public const string NotConfiguredText = "não configurado";

    /// <summary>Text of a source that is switched off.</summary>
    public const string DisabledText = "desligado";

    /// <summary>Text while collecting.</summary>
    public const string RunningText = "atualizando…";

    /// <summary>
    /// Combines the sources of an area. Priority: demonstration, running, error, not configured, then
    /// up to date / waiting, and "off" only when every source is off.
    /// </summary>
    public static AreaStatus Evaluate(
        IReadOnlyList<string> sourceIds,
        IReadOnlyDictionary<string, SourceStatus> statuses,
        AllstatsSettings settings,
        DateTimeOffset now)
    {
        if (settings.DemoMode)
        {
            return new AreaStatus(AreaStatusKind.Demo, "modo demonstração");
        }

        List<SourceStatus> known = sourceIds.Where(statuses.ContainsKey).Select(id => statuses[id]).ToList();
        if (known.Count == 0)
        {
            return new AreaStatus(AreaStatusKind.NotConfigured, NotConfiguredText, OffersSettings: true);
        }

        if (known.Any(s => s.State == SourceState.Running))
        {
            return new AreaStatus(AreaStatusKind.Running, RunningText);
        }

        SourceStatus? failed = known.FirstOrDefault(s => s.State == SourceState.Error);
        if (failed is { LastErrorKind: CollectorErrorKind.Unauthorized } && !string.IsNullOrWhiteSpace(failed.LastMessage))
        {
            // The login or the credentials are gone: say so and offer Settings ("entrar de novo"), the data already stored stays on screen.
            return new AreaStatus(AreaStatusKind.Error, failed.LastMessage, OffersSettings: true);
        }

        if (failed is not null)
        {
            string message = string.IsNullOrWhiteSpace(failed.LastMessage) ? "falha ao atualizar" : failed.LastMessage;
            return new AreaStatus(AreaStatusKind.Error, "erro: " + message);
        }

        if (known.Any(s => s.State == SourceState.NotConfigured))
        {
            return new AreaStatus(AreaStatusKind.NotConfigured, NotConfiguredText, OffersSettings: true);
        }

        if (known.All(s => s.State == SourceState.Disabled))
        {
            return new AreaStatus(AreaStatusKind.Disabled, DisabledText);
        }

        DateTimeOffset? last = known.Where(s => s.State != SourceState.Disabled && s.LastSuccessAt is not null)
            .Select(s => s.LastSuccessAt).Max();
        return last is { } at
            ? new AreaStatus(AreaStatusKind.Ok, "atualizado " + PtBr.Ago(at, now))
            : new AreaStatus(AreaStatusKind.Running, "aguardando a primeira atualização");
    }
}
