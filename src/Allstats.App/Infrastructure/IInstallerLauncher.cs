using System.Diagnostics;
using System.Windows;
using Allstats.Core.Updates;

namespace Allstats.App.Infrastructure;

/// <summary>Runs a downloaded installer that the updater already checked, then lets the app quit.</summary>
public interface IInstallerLauncher
{
    /// <summary>Starts the installer silently and quits the app, so the installer can replace its files and open the new version.</summary>
    void Run(string installerPath);
}

/// <summary><see cref="IInstallerLauncher"/> over <see cref="Process"/>.</summary>
public sealed class ProcessInstallerLauncher : IInstallerLauncher
{
    /// <inheritdoc />
    public void Run(string installerPath)
    {
        Process.Start(new ProcessStartInfo(installerPath, Updater.InstallerArguments) { UseShellExecute = false })?.Dispose();
        Application.Current?.Dispatcher.BeginInvoke(() => (Application.Current as App)?.Quit());
    }
}
