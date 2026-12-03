using CommunityToolkit.Mvvm.ComponentModel;
using Serilog.Events;
using XIVLauncher.Settings;
using XIVLauncher.Support;

namespace XIVLauncher.Windows.ViewModel;

public partial class AdvancedSettingsViewModel : ObservableObject
{
    private readonly ISettingsStore _settingsStore;

    public AdvancedSettingsViewModel
    (
        ISettingsStore settingsStore
    ) =>
        _settingsStore = settingsStore;

    [ObservableProperty]
    public partial bool TreatNonZeroExitCodeAsFailure { get; set; }

    [ObservableProperty]
    public partial bool EnableVerboseLog { get; set; }

    [ObservableProperty]
    public partial bool EnableSkipUpdate { get; set; }

    public void Load()
    {
        TreatNonZeroExitCodeAsFailure = _settingsStore.Settings.Game.TreatNonZeroExitCodeAsFailure;
        EnableSkipUpdate              = _settingsStore.Settings.Patch.EnableSkipUpdate;
        EnableVerboseLog              = LogInit.LevelSwitch?.MinimumLevel == LogEventLevel.Verbose;
    }

    public void Save()
    {
        _settingsStore.Update
        (settings =>
            {
                settings.Game.TreatNonZeroExitCodeAsFailure = TreatNonZeroExitCodeAsFailure;
                settings.Patch.EnableSkipUpdate             = EnableSkipUpdate;
                settings.Advanced.EnableVerboseLog          = EnableVerboseLog;
            }
        );

        if (LogInit.LevelSwitch != null)
            LogInit.LevelSwitch.MinimumLevel = EnableVerboseLog ?
                                                   LogEventLevel.Verbose :
                                                   LogInit.GetDefaultLevel();
    }
}
