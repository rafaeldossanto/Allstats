using Allstats.App.Formatting;
using Allstats.Core.Config;
using Allstats.Core.Overview;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Allstats.App.ViewModels;

/// <summary>
/// "Hide values": while on, money and health numbers show <see cref="PtBr.Mask"/> so the screen can be shared.
/// The choice is saved in the settings. Every view model builds its sensitive text through this class.
/// </summary>
public sealed partial class DisplayState : ObservableObject
{
    private readonly ISettingsStore _settings;

    /// <summary>Creates the state from the saved choice.</summary>
    public DisplayState(ISettingsStore settings)
    {
        _settings = settings;
        _hideValues = settings.Current.HideValues;
    }

    /// <summary>Whether sensitive values are masked.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ToggleTooltip))]
    private bool _hideValues;

    /// <summary>Tooltip of the eye button.</summary>
    public string ToggleTooltip => HideValues ? "Mostrar valores" : "Ocultar valores";

    /// <summary>Masks a sensitive text when values are hidden.</summary>
    public string Sensitive(string text) => HideValues ? PtBr.Mask : text;

    /// <summary>Money (BRL, or the given currency), or a dash when missing.</summary>
    public string Money(decimal? value, string? currency = null) =>
        value is null ? PtBr.Missing : Sensitive(PtBr.Money(value.Value, currency));

    /// <summary>A health value with its unit, or a dash when missing.</summary>
    public string Health(HealthMetric metric, double? value) =>
        value is null ? PtBr.Missing : Sensitive(HealthFormat.Value(metric, value.Value));

    /// <summary>Flips the choice and saves it.</summary>
    [RelayCommand]
    private async Task ToggleAsync()
    {
        await SetAsync(!HideValues);
    }

    /// <summary>Sets the choice and saves it.</summary>
    public async Task SetAsync(bool hide)
    {
        HideValues = hide;
        if (_settings.Current.HideValues != hide)
        {
            await _settings.SaveAsync(_settings.Current with { HideValues = hide });
        }
    }
}
