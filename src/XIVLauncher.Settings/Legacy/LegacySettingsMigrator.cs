namespace XIVLauncher.Settings.Legacy;

internal static class LegacySettingsMigrator
{
    public static LauncherSettings Migrate
    (
        LegacyLauncherSettingsV3 legacy,
        string                   roamingPath
    )
    {
        var settings = new LauncherSettings
        {
            SchemaVersion = LauncherSettings.CURRENT_SCHEMA_VERSION,
            Game = new()
            {
                GamePath                      = legacy.GamePath,
                WeGamePath                    = NormalizeWeGamePath(legacy.WeGamePath),
                PatchPath                     = legacy.PatchPath ?? new DirectoryInfo(Path.Combine(roamingPath, "patches")),
                AdditionalLaunchArgs          = legacy.AdditionalLaunchArgs,
                SelectedServer                = legacy.SelectedServer,
                FastLogin                     = legacy.FastLogin,
                EncryptArgumentsV2            = legacy.EncryptArgumentsV2,
                DPIAwareness                  = legacy.DPIAwareness,
                TreatNonZeroExitCodeAsFailure = legacy.TreatNonZeroExitCodeAsFailure,
                ExitLauncherWhenGameExit      = legacy.ExitLauncherWhenGameExit
            },
            Login = new()
            {
                SelectedLoginType                       = legacy.SelectedLoginType,
                AutoLoginToLastAccount                  = legacy.AutoLoginToLastAccount,
                RequireDeviceProfileSetupForNewLogin    = legacy.RequireDeviceProfileSetupForNewLogin,
                RequireDeviceProfileSetupForQRCodeLogin = legacy.RequireDeviceProfileSetupForQRCodeLogin
            },
            Dalamud = new()
            {
                Enabled                       = legacy.DalamudEnabled,
                LoadMethod                    = legacy.DalamudLoadMethod,
                InjectionDelayMS              = legacy.DalamudInjectionDelayMS,
                ManualInjectAutoInjectEnabled = legacy.ManualInjectAutoInjectEnabled,
                ManualInjectDelayMs           = legacy.ManualInjectDelayMs
            },
            Patch = new()
            {
                AskBeforePatchInstall = legacy.AskBeforePatchInstall,
                SpeedLimitBytes       = legacy.SpeedLimitBytes,
                KeepPatches           = legacy.KeepPatches,
                VersionUpgradeLevel   = legacy.VersionUpgradeLevel,
                EnableSkipUpdate      = legacy.EnableSkipUpdate
            },
            CompanionApp = new()
            {
                CompanionAppList             = legacy.CompanionAppList,
                HasComplainedAboutGShadeDXGI = legacy.HasComplainedAboutGShadeDXGI
            },
            Account = new()
            {
                CurrentAccountID = legacy.CurrentAccountID,
                CredType         = legacy.CredType
            },
            UI = new()
            {
                MainWindowPlacement = legacy.MainWindowPlacement
            },
            Advanced = new()
            {
                EnableVerboseLog = legacy.EnableVerboseLog
            }
        };

        return settings;
    }

    /// <summary>
    ///     将历史版本中指向 sdo/sdologin 子目录的 WeGame 路径还原为游戏根目录.
    /// </summary>
    private static DirectoryInfo? NormalizeWeGamePath
    (
        DirectoryInfo? weGamePath
    )
    {
        if (weGamePath?.Parent is not { Parent: { } gameRoot } parent                       ||
            !string.Equals(parent.Name,     "sdo",      StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(weGamePath.Name, "sdologin", StringComparison.OrdinalIgnoreCase))
            return weGamePath;

        return gameRoot;
    }
}
