using Allstats.Core.Overview;

namespace Allstats.App.Formatting;

/// <summary>How workout values are written on screen (pt-BR).</summary>
public static class TrainingFormat
{
    /// <summary>The Portuguese name of a Strava sport type.</summary>
    public static string Sport(string sportType) => sportType switch
    {
        "Run" => "Corrida",
        "TrailRun" => "Corrida em trilha",
        "VirtualRun" => "Corrida na esteira",
        "Walk" => "Caminhada",
        "Hike" => "Trilha",
        "Ride" => "Pedal",
        "MountainBikeRide" => "Mountain bike",
        "GravelRide" => "Gravel",
        "EBikeRide" or "EMountainBikeRide" => "Bike elétrica",
        "VirtualRide" => "Pedal virtual",
        "Swim" => "Natação",
        "WeightTraining" => "Musculação",
        "Workout" => "Treino",
        "Crossfit" => "Crossfit",
        "HighIntensityIntervalTraining" => "HIIT",
        "Yoga" => "Yoga",
        "Pilates" => "Pilates",
        "Elliptical" => "Elíptico",
        "StairStepper" => "Escada",
        "Rowing" or "VirtualRow" => "Remo",
        "Soccer" => "Futebol",
        "Tennis" => "Tênis",
        "Padel" => "Padel",
        "Surfing" => "Surfe",
        _ => sportType,
    };

    /// <summary>The Portuguese name of a sport group (<see cref="TrainingRules.Group"/>).</summary>
    public static string Group(string group) => group switch
    {
        "run" => "Corrida",
        "ride" => "Pedal",
        "swim" => "Natação",
        "walk" => "Caminhada e trilha",
        _ => "Outros treinos",
    };

    /// <summary>A distance: <c>850 m</c>, <c>12,4 km</c>, <c>1.204 km</c>.</summary>
    public static string Distance(double meters) => meters switch
    {
        < 1000 => PtBr.Integer(meters) + " m",
        < 100_000 => PtBr.Decimal(meters / 1000, 1) + " km",
        _ => PtBr.Integer(meters / 1000) + " km",
    };

    /// <summary>A duration as a clock: <c>45:10</c>, <c>1:02:15</c>.</summary>
    public static string Clock(int seconds)
    {
        var time = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return time.TotalHours >= 1
            ? $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}"
            : $"{time.Minutes}:{time.Seconds:00}";
    }

    /// <summary>A running pace from a speed in m/s: <c>4:52 /km</c>.</summary>
    public static string Pace(double metersPerSecond)
    {
        if (metersPerSecond <= 0)
        {
            return PtBr.Missing;
        }

        int seconds = (int)Math.Round(1000 / metersPerSecond);
        return $"{seconds / 60}:{seconds % 60:00} /km";
    }

    /// <summary>A speed from m/s: <c>28,4 km/h</c>.</summary>
    public static string Speed(double metersPerSecond) => PtBr.Decimal(metersPerSecond * 3.6, 1) + " km/h";

    /// <summary>The pace of a run, the speed of a ride, nothing for the rest.</summary>
    public static string PaceOrSpeed(string sportType, double? metersPerSecond) => metersPerSecond is not { } speed || speed <= 0
        ? string.Empty
        : TrainingRules.Group(sportType) switch
        {
            "run" or "walk" => Pace(speed),
            "ride" => Speed(speed),
            "swim" => $"{(int)Math.Round(100 / speed) / 60}:{(int)Math.Round(100 / speed) % 60:00} /100 m",
            _ => string.Empty,
        };

    /// <summary>The Portuguese name of a best-effort distance.</summary>
    public static string RecordName(string name) => name.ToLowerInvariant() switch
    {
        "1k" => "1 km",
        "1 mile" => "1 milha",
        "5k" => "5 km",
        "10k" => "10 km",
        "half-marathon" => "Meia maratona",
        "marathon" => "Maratona",
        _ => name,
    };
}
