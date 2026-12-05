using System.Reflection;
using Allstats.Core.Updates;

namespace Allstats.App.Infrastructure;

/// <summary>The version of the running app, as the build stamped it (<c>-p:Version=</c>, which the release workflow takes from the tag).</summary>
public static class AppVersion
{
    /// <summary>The running version; <c>1.0.0</c> for a build without one.</summary>
    public static Version Current { get; } = Parse(
        typeof(AppVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion);

    /// <summary>Reads <c>1.2.3</c>, <c>1.2.3+abcdef</c> and <c>1.2.3-rc1</c>; a text that is not a version is <c>0.0.0</c>.</summary>
    public static Version Parse(string? text)
    {
        string core = (text ?? string.Empty).Split('+', '-')[0];
        return Version.TryParse(core, out Version? version) ? GitHubReleases.Comparable(version) : new Version(0, 0, 0);
    }
}
