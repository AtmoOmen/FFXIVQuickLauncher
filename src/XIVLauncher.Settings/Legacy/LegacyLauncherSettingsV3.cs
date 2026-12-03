using XIVLauncher.Accounts.Cred;
using XIVLauncher.Core;
using XIVLauncher.Dalamud;
using XIVLauncher.Game.CompanionApp;
using XIVLauncher.Login.Models;

namespace XIVLauncher.Settings.Legacy;

/// <summary>
///     历史 V3 扁平配置结构, 仅用于无损读取 launcherConfigV3.json.
/// </summary>
internal sealed class LegacyLauncherSettingsV3
{
    public DirectoryInfo? GamePath { get; set; }

    public DirectoryInfo? WeGamePath { get; set; }

    public DirectoryInfo? PatchPath { get; set; }

    public string AdditionalLaunchArgs { get; set; } = string.Empty;

    public LoginType SelectedLoginType { get; set; } = LoginType.Slide;

    public int SelectedServer { get; set; }

    public bool FastLogin { get; set; } = true;

    public bool AutoLoginToLastAccount { get; set; } = true;

    public bool EncryptArgumentsV2 { get; set; } = true;

    public DPIAwareness DPIAwareness { get; set; } = DPIAwareness.Aware;

    public bool TreatNonZeroExitCodeAsFailure { get; set; }

    public bool ExitLauncherWhenGameExit { get; set; }

    public bool DalamudEnabled { get; set; } = true;

    public DalamudLoadMethod DalamudLoadMethod { get; set; } = DalamudLoadMethod.EntryPoint;

    public decimal DalamudInjectionDelayMS { get; set; }

    public bool ManualInjectAutoInjectEnabled { get; set; }

    public decimal ManualInjectDelayMs { get; set; }

    public List<CompanionAppEntry> CompanionAppList { get; set; } = [];

    /// <summary>历史字段名, 非空时同步到 CompanionAppList</summary>
    public List<CompanionAppEntry>? AddonList
    {
        get => null;
        set
        {
            if (value is { Count: > 0 })
                CompanionAppList = value;
        }
    }

    public bool HasComplainedAboutGShadeDXGI { get; set; }

    public bool AskBeforePatchInstall { get; set; } = true;

    public long SpeedLimitBytes { get; set; }

    public bool KeepPatches { get; set; }

    public string CurrentAccountID { get; set; } = string.Empty;

    public bool RequireDeviceProfileSetupForNewLogin { get; set; }

    public bool RequireDeviceProfileSetupForQRCodeLogin { get; set; }

    public CredType CredType { get; set; } = CredType.WindowsCredManager;

    public WindowPlacement? MainWindowPlacement { get; set; }

    public int VersionUpgradeLevel { get; set; }

    public bool EnableSkipUpdate { get; set; }

    public bool EnableVerboseLog { get; set; }
}
