using Cockpit.Core.Config;

namespace Cockpit.Sources.Ai;

/// <summary>
/// Points the MiniInfos code at Cockpit's own data folder. MiniInfos reads <c>MINIINFOS_DATA_DIR</c> once, into a static
/// (<c>AppPaths.Data</c>), the first time any of its types is touched, so the variable has to be set before that.
/// </summary>
public static class AiDataEnvironment
{
    /// <summary>The variable the MiniInfos code reads.</summary>
    public const string MiniInfosDataDirVariable = "MINIINFOS_DATA_DIR";

    /// <summary>Sets <c>MINIINFOS_DATA_DIR</c> for this process to <see cref="CockpitPaths.AiDataDir"/>.</summary>
    public static void Apply(CockpitPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        Environment.SetEnvironmentVariable(MiniInfosDataDirVariable, paths.AiDataDir);
    }
}
