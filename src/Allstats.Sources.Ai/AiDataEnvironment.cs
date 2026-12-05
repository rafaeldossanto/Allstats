using Allstats.Core.Config;

namespace Allstats.Sources.Ai;

/// <summary>
/// Points the MiniInfos code at Allstats's own data folder. MiniInfos reads <c>MINIINFOS_DATA_DIR</c> once, into a static
/// (<c>AppPaths.Data</c>), the first time any of its types is touched, so the variable has to be set before that.
/// </summary>
public static class AiDataEnvironment
{
    /// <summary>The variable the MiniInfos code reads.</summary>
    public const string MiniInfosDataDirVariable = "MINIINFOS_DATA_DIR";

    /// <summary>Sets <c>MINIINFOS_DATA_DIR</c> for this process to <see cref="AllstatsPaths.AiDataDir"/>.</summary>
    public static void Apply(AllstatsPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        Environment.SetEnvironmentVariable(MiniInfosDataDirVariable, paths.AiDataDir);
    }
}
