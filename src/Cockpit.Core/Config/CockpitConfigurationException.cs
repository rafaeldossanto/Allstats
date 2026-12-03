namespace Cockpit.Core.Config;

/// <summary>
/// Thrown when configuration is missing or invalid. The message never contains a secret value,
/// a connection string or file contents.
/// </summary>
public sealed class CockpitConfigurationException : Exception
{
    /// <summary>Creates the exception with a safe message.</summary>
    public CockpitConfigurationException(string message)
        : base(message)
    {
    }
}
