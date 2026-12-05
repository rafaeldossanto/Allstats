using Allstats.Core.Overview;

namespace Allstats.App.Formatting;

/// <summary>Names and units of the health metrics, in pt-BR.</summary>
public static class HealthFormat
{
    /// <summary>The display name of a metric.</summary>
    public static string Name(HealthMetric metric) => metric switch
    {
        HealthMetric.Steps => "Passos",
        HealthMetric.ActiveZoneMinutes => "Minutos em zona ativa",
        HealthMetric.RestingHeartRate => "FC de repouso",
        HealthMetric.HeartRateVariability => "Variabilidade da FC",
        HealthMetric.Spo2 => "Oxigênio no sangue (SpO2)",
        HealthMetric.SleepMinutes => "Sono",
        HealthMetric.Weight => "Peso",
        HealthMetric.Distance => "Distância",
        _ => metric.ToString(),
    };

    /// <summary>A metric value with its unit (<c>8.432</c>, <c>58 bpm</c>, <c>7 h 32 min</c>...).</summary>
    public static string Value(HealthMetric metric, double value) => metric switch
    {
        HealthMetric.Steps => PtBr.Integer(value),
        HealthMetric.ActiveZoneMinutes => $"{PtBr.Integer(value)} min",
        HealthMetric.RestingHeartRate => $"{PtBr.Integer(value)} bpm",
        HealthMetric.HeartRateVariability => $"{PtBr.Decimal(value)} ms",
        HealthMetric.Spo2 => PtBr.Percent(value),
        HealthMetric.SleepMinutes => PtBr.Hours(value),
        HealthMetric.Weight => $"{PtBr.Decimal(value)} kg",
        HealthMetric.Distance => $"{PtBr.Decimal(value, 2)} km",
        _ => PtBr.Decimal(value),
    };
}
