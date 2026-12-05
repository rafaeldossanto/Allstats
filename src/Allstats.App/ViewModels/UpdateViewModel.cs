using Allstats.App.Infrastructure;
using Allstats.Core.Updates;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Allstats.App.ViewModels;

/// <summary>
/// The discreet notice about a new version: appears when the updater finds one, offers "Atualizar", shows the download and
/// the failure. Nothing is downloaded or run until the user clicks.
/// </summary>
public sealed partial class UpdateViewModel : ObservableObject, IDisposable
{
    private readonly Updater _updater;
    private readonly IUiDispatcher _ui;

    /// <summary>Creates the notice and follows the updater.</summary>
    public UpdateViewModel(Updater updater, IUiDispatcher ui)
    {
        _updater = updater;
        _ui = ui;
        updater.Changed += OnChanged;
        Refresh();
    }

    /// <summary>Whether the notice shows.</summary>
    [ObservableProperty]
    private bool _isVisible;

    /// <summary>Whether the notice is about the download (the progress bar shows).</summary>
    [ObservableProperty]
    private bool _isDownloading;

    /// <summary>Whether the button shows (not while downloading or installing).</summary>
    [ObservableProperty]
    private bool _canInstall;

    /// <summary>The sentence, in Portuguese.</summary>
    [ObservableProperty]
    private string _text = string.Empty;

    /// <summary>The label of the button.</summary>
    [ObservableProperty]
    private string _buttonText = "Atualizar";

    /// <summary>How much of the installer has come, 0 to 1.</summary>
    [ObservableProperty]
    private double _progress;

    /// <summary>Downloads, checks and runs the installer (the click on "Atualizar").</summary>
    [RelayCommand]
    private Task InstallAsync() => _updater.InstallAsync();

    /// <inheritdoc />
    public void Dispose() => _updater.Changed -= OnChanged;

    private void OnChanged() => _ui.Post(Refresh);

    private void Refresh()
    {
        string version = _updater.Available?.Version.ToString(3) ?? string.Empty;
        UpdateStage stage = _updater.Stage;
        IsVisible = stage != UpdateStage.None;
        IsDownloading = stage == UpdateStage.Downloading;
        CanInstall = stage is UpdateStage.Available or UpdateStage.Failed;
        Progress = _updater.Progress;
        ButtonText = stage == UpdateStage.Failed ? "Tentar de novo" : "Atualizar";
        Text = stage switch
        {
            UpdateStage.Available => $"Há uma versão nova do Allstats: {version}.",
            UpdateStage.Downloading => $"Baixando a versão {version}… {(int)(_updater.Progress * 100)}%",
            UpdateStage.Installing => "Instalando. O Allstats vai fechar e abrir de novo.",
            UpdateStage.Failed => "Não foi possível baixar ou conferir a atualização. Nada foi instalado.",
            _ => string.Empty,
        };
    }
}
