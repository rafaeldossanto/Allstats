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

/// <summary>Reads the real process environment.</summary>
public sealed class ProcessEnvironmentVariables : IEnvironmentVariables
{
    /// <inheritdoc />
    public string? Get(string name)
    {
        string? value = Environment.GetEnvironmentVariable(name);
        return string.IsNullOrEmpty(value) ? null : value;
    }
}
