using System.Runtime.InteropServices;
using Allstats.Core.Config;

namespace Allstats.App.Infrastructure;

/// <summary>The "open with Windows" switch: a shortcut in the user's Startup folder.</summary>
public interface IStartupShortcut
{
    /// <summary>Whether the shortcut exists. Setting it creates or deletes the shortcut.</summary>
    bool IsOn { get; set; }
}

/// <summary>
/// <see cref="IStartupShortcut"/> as MiniInfos does it: a <c>.lnk</c> created through <c>WScript.Shell</c>.
/// The shortcut passes <see cref="Arguments"/> so the app starts hidden in the tray.
/// </summary>
public sealed class StartupShortcut : IStartupShortcut
{
    /// <summary>What the shortcut passes: start hidden, in the tray.</summary>
    public const string Arguments = "--tray";

    private readonly string _folder;

    /// <summary>Creates the switch over the given Startup folder.</summary>
    public StartupShortcut(string folder) => _folder = folder;

    /// <summary>The current user's Startup folder.</summary>
    public static string DefaultFolder => Environment.GetFolderPath(Environment.SpecialFolder.Startup);

    private string FilePath => Path.Combine(_folder, "Allstats.lnk");

    /// <summary>
    /// Replaces the shortcut of the former name (<see cref="LegacyNames.StartupShortcutFileName"/>) with this one, so "open with
    /// Windows" stays on after the rename. The old one is deleted only once the new one exists.
    /// </summary>
    public void ReplaceLegacy()
    {
        string legacy = Path.Combine(_folder, LegacyNames.StartupShortcutFileName);
        if (!File.Exists(legacy))
        {
            return;
        }

        IsOn = true;
        if (!IsOn)
        {
            return;
        }

        try
        {
            File.Delete(legacy);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <inheritdoc />
    public bool IsOn
    {
        get => File.Exists(FilePath);
        set
        {
            if (value == IsOn)
            {
                return;
            }

            if (value)
            {
                Create();
            }
            else
            {
                Delete();
            }
        }
    }

    private void Create()
    {
        if (Environment.ProcessPath is not { } app || Type.GetTypeFromProgID("WScript.Shell") is not { } shellType)
        {
            return;
        }

        object? shell = null;
        object? link = null;
        try
        {
            Directory.CreateDirectory(_folder);
            shell = Activator.CreateInstance(shellType);
            link = ((dynamic)shell!).CreateShortcut(FilePath);
            dynamic shortcut = link!;
            shortcut.TargetPath = app;
            shortcut.Arguments = Arguments;
            shortcut.WorkingDirectory = Path.GetDirectoryName(app);
            shortcut.Description = "Allstats";
            shortcut.Save();
        }
        catch (Exception exception) when (exception is COMException or IOException or UnauthorizedAccessException)
        {
        }
        finally
        {
            if (link is not null)
            {
                Marshal.FinalReleaseComObject(link);
            }

            if (shell is not null)
            {
                Marshal.FinalReleaseComObject(shell);
            }
        }
    }

    private void Delete()
    {
        try
        {
            File.Delete(FilePath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }
}
