namespace Allstats.Core.Config;

/// <summary>
/// Read access to process environment variables. Together with the credential vault this is the only
/// way configuration enters the app, and it is used only inside <c>Allstats.Core.Config</c>.
/// </summary>
public interface IEnvironmentVariables
{
    /// <summary>Returns the value of the variable, or <c>null</c> when it is unset or empty.</summary>
    string? Get(string name);
}

/// <summary>
/// Reads the real process environment. An <c>ALLSTATS_*</c> variable that is unset falls back to its former name
/// (<c>COCKPIT_*</c>, see <see cref="LegacyNames.EnvironmentVariable"/>), so a setup made before the rename keeps working.
/// </summary>
public sealed class ProcessEnvironmentVariables : IEnvironmentVariables
{
    /// <inheritdoc />
    public string? Get(string name)
    {
        string? value = Read(name);
        if (value is null && LegacyNames.EnvironmentVariable(name) is { } legacy)
        {
            value = Read(legacy);
        }

        return value;
    }

    private static string? Read(string name)
    {
        string? value = Environment.GetEnvironmentVariable(name);
        return string.IsNullOrEmpty(value) ? null : value;
    }
}
