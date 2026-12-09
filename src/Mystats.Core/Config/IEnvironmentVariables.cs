namespace Mystats.Core.Config;

/// <summary>
/// Read access to process environment variables. Together with the credential vault this is the only
/// way configuration enters the app, and it is used only inside <c>Mystats.Core.Config</c>.
/// </summary>
public interface IEnvironmentVariables
{
    /// <summary>Returns the value of the variable, or <c>null</c> when it is unset or empty.</summary>
    string? Get(string name);
}

/// <summary>
/// Reads the real process environment. A <c>MYSTATS_*</c> variable that is unset falls back to its former names, the newest
/// first (<c>ALLSTATS_*</c>, then <c>COCKPIT_*</c>; see <see cref="LegacyNames.EnvironmentVariables"/>), so a setup made
/// before a rename keeps working.
/// </summary>
public sealed class ProcessEnvironmentVariables : IEnvironmentVariables
{
    /// <inheritdoc />
    public string? Get(string name)
    {
        string? value = Read(name);
        if (value is not null)
        {
            return value;
        }

        foreach (string legacy in LegacyNames.EnvironmentVariables(name))
        {
            if (Read(legacy) is { } former)
            {
                return former;
            }
        }

        return null;
    }

    private static string? Read(string name)
    {
        string? value = Environment.GetEnvironmentVariable(name);
        return string.IsNullOrEmpty(value) ? null : value;
    }
}
