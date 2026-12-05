namespace Allstats.Core.Config;

/// <summary>
/// A secret in memory. <see cref="ToString"/> returns <c>***</c> so an accidental log line or
/// string interpolation cannot leak it; call <see cref="Reveal"/> at the single place that needs the text.
/// </summary>
public sealed class SecretValue
{
    private readonly string _value;

    /// <summary>Wraps a non-empty secret.</summary>
    public SecretValue(string value)
    {
        ArgumentException.ThrowIfNullOrEmpty(value);
        _value = value;
    }

    /// <summary>Returns the secret text. Never log or display the result.</summary>
    public string Reveal() => _value;

    /// <summary>Always <c>***</c>.</summary>
    public override string ToString() => "***";
}
