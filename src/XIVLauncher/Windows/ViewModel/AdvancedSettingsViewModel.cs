using CommunityToolkit.Mvvm.ComponentModel;
using Serilog.Events;
using XIVLauncher.Settings;
using XIVLauncher.Support;

namespace XIVLauncher.Windows.ViewModel;

public partial class AdvancedSettingsViewModel
(
    ISettingsStore settingsStore
) : ObservableObject
{
    [ObservableProperty]
    public partial bool TreatNonZeroExitCodeAsFailure { get; set; }

    [ObservableProperty]
    public partial bool EnableVerboseLog { get; set; }

    [ObservableProperty]
    public partial bool EnableSkipUpdate { get; set; }

    public void Load()
    {
        TreatNonZeroExitCodeAsFailure = settingsStore.Settings.Game.TreatNonZeroExitCodeAsFailure;
        EnableSkipUpdate              = settingsStore.Settings.Patch.EnableSkipUpdate;
        EnableVerboseLog              = LogInit.LevelSwitch?.MinimumLevel == LogEventLevel.Verbose;
    }

    public void Save()
    {
        settingsStore.Update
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
