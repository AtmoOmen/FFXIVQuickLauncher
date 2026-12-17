using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using XIVLauncher.Accounts;
using XIVLauncher.Accounts.Cred;
using XIVLauncher.Core;
using XIVLauncher.Core.Constants;
using XIVLauncher.Core.Utilities;
using XIVLauncher.Game.CompanionApp;
using XIVLauncher.Dalamud;
using XIVLauncher.Login.WeGame;
using XIVLauncher.Settings;
using XIVLauncher.Themes;
using XIVLauncher.Windows.Dialogs;
using XIVLauncher.Windows.Services;

namespace XIVLauncher.Windows.ViewModel;

public sealed partial class SettingsWindowViewModel : ObservableObject
{
    public ObservableCollection<CompanionAppEntry>  CompanionAppEntries { get; } = [];
    public ObservableCollection<CredTypeOptionItem> CredTypeOptions     { get; } = [];

    public bool CanEditSelectedCompanionApp =>
        SelectedCompanionAppEntry?.CompanionApp != null;

    public bool GamePathWarningVisibility =>
        !string.IsNullOrWhiteSpace(GamePathWarningMessage);

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OpenOriginalLauncherCommand))]
    public partial string GamePath { get; set; } = string.Empty;

    partial void OnGamePathChanged
    (
        string value
    ) =>
        RefreshGamePathWarning(value);

    [ObservableProperty]
    public partial string PatchPath { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string WeGamePath { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool AskBeforePatching { get; set; }

    [ObservableProperty]
    public partial bool ExitLauncherAfterGameExit { get; set; }

    [ObservableProperty]
    public partial bool KeepPatches { get; set; }

    [ObservableProperty]
    public partial bool AutoLoginToLastAccount { get; set; }

    [ObservableProperty]
    public partial bool RequireDeviceProfileSetupForNewAccountLogin { get; set; }

    [ObservableProperty]
    public partial bool RequireDeviceProfileSetupForQRCodeLogin { get; set; }

    public decimal? DalamudInjectionDelayMs
    {
        get;
        set
        {
            var clamped = value.HasValue ?
                              Math.Clamp(value.Value, 0, DalamudLaunchOptions.MAX_DELAY_INITIALIZE_MS) :
                              value;

            // 即便钳制后与当前值相同, 也要刷新 TextBox, 把超限的输入回退到上限
            if (!SetProperty(ref field, clamped) && value != clamped)
                OnPropertyChanged();
        }
    }

    [ObservableProperty]
    public partial decimal? ManualInjectDelayMs { get; set; }

    [ObservableProperty]
    public partial bool EnableHooks { get; set; }

    [ObservableProperty]
    public partial string LaunchArgs { get; set; } = string.Empty;

    [ObservableProperty]
    public partial int DpiAwarenessIndex { get; set; } = (int)DPIAwareness.Unaware;

    [ObservableProperty]
    public partial decimal? SpeedLimitMb { get; set; }

    [ObservableProperty]
    public partial CredType SelectedCredType { get; set; } = CredType.WindowsCredManager;

    partial void OnSelectedCredTypeChanged
    (
        CredType value
    ) =>
        SyncSelectedCredTypeOption(value);

    [ObservableProperty]
    public partial CredTypeOptionItem? SelectedCredTypeOption { get; set; }

    partial void OnSelectedCredTypeOptionChanged
    (
        CredTypeOptionItem? value
    )
    {
        if (value == null || SelectedCredType == value.Value)
            return;

        SelectedCredType = value.Value;
    }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(EditSelectedCompanionAppCommand))]
    [NotifyCanExecuteChangedFor(nameof(RemoveSelectedCompanionAppCommand))]
    public partial CompanionAppEntry? SelectedCompanionAppEntry { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GamePathWarningVisibility))]
    public partial string GamePathWarningMessage { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string VersionLabelText { get; set; } = "XIVLauncher";

    [ObservableProperty]
    public partial string CommitLabelText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAppearanceSystem), nameof(IsAppearanceLight), nameof(IsAppearanceDark))]
    public partial AppearanceMode SelectedAppearanceMode { get; set; } = AppearanceMode.Dark;

    partial void OnSelectedAppearanceModeChanged
    (
        AppearanceMode value
    )
    {
        if (!isReloading)
            ThemeManager.Apply(value, SelectedThemeAccent);
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAccentOrange), nameof(IsAccentBlue), nameof(IsAccentPurple))]
    public partial ThemeAccent SelectedThemeAccent { get; set; } = ThemeAccent.Orange;

    partial void OnSelectedThemeAccentChanged
    (
        ThemeAccent value
    )
    {
        if (!isReloading)
            ThemeManager.Apply(SelectedAppearanceMode, value);
    }

    public bool IsAppearanceSystem
    {
        get => SelectedAppearanceMode == AppearanceMode.System;
        set
        {
            if (value)
                SelectedAppearanceMode = AppearanceMode.System;
        }
    }

    public bool IsAppearanceLight
    {
        get => SelectedAppearanceMode == AppearanceMode.Light;
        set
        {
            if (value)
                SelectedAppearanceMode = AppearanceMode.Light;
        }
    }

    public bool IsAppearanceDark
    {
        get => SelectedAppearanceMode == AppearanceMode.Dark;
        set
        {
            if (value)
                SelectedAppearanceMode = AppearanceMode.Dark;
        }
    }

    public bool IsAccentOrange
    {
        get => SelectedThemeAccent == ThemeAccent.Orange;
        set
        {
            if (value)
                SelectedThemeAccent = ThemeAccent.Orange;
        }
    }

    public bool IsAccentBlue
    {
        get => SelectedThemeAccent == ThemeAccent.Blue;
        set
        {
            if (value)
                SelectedThemeAccent = ThemeAccent.Blue;
        }
    }

    public bool IsAccentPurple
    {
        get => SelectedThemeAccent == ThemeAccent.Purple;
        set
        {
            if (value)
                SelectedThemeAccent = ThemeAccent.Purple;
        }
    }

    private const int BYTES_TO_MB = 1048576;

    private readonly IAccountService        accountService;
    private readonly AppPaths               appPaths;
    private readonly ICredentialService     credentialService;
    private readonly IDialogService         dialogService;
    private readonly IExternalLaunchService externalLaunchService;
    private readonly ISettingsStore         settingsStore;

    private bool isReloading;

    internal SettingsWindowViewModel
    (
        ISettingsStore         settingsStore,
        IAccountService        accountService,
        ICredentialService     credentialService,
        IDialogService         dialogService,
        IExternalLaunchService externalLaunchService,
        AppPaths               appPaths
    )
    {
        this.settingsStore         = settingsStore;
        this.accountService        = accountService;
        this.credentialService     = credentialService;
        this.dialogService         = dialogService;
        this.externalLaunchService = externalLaunchService;
        this.appPaths              = appPaths;

        InitializeCredTypeOptions();
        ReloadFromSettings();
    }

    [RelayCommand]
    private void AddCompanionApp()
    {
        var result = dialogService.ShowCompanionAppSetup();
        if (result == null || string.IsNullOrWhiteSpace(result.FilePath))
            return;

        CompanionAppEntries.Add
        (
            new CompanionAppEntry
            {
                IsEnabled    = true,
                CompanionApp = result
            }
        );
    }

    [RelayCommand(CanExecute = nameof(CanEditSelectedCompanionApp))]
    private void EditSelectedCompanionApp()
    {
        if (SelectedCompanionAppEntry?.CompanionApp is not { } companionApp)
            return;

        var index  = CompanionAppEntries.IndexOf(SelectedCompanionAppEntry);
        var result = dialogService.ShowCompanionAppSetup(companionApp);
        if (result == null || index < 0)
            return;

        CompanionAppEntries[index] = new CompanionAppEntry
        {
            IsEnabled    = SelectedCompanionAppEntry.IsEnabled,
            CompanionApp = result
        };
        SelectedCompanionAppEntry = CompanionAppEntries[index];
    }

    [RelayCommand(CanExecute = nameof(CanRemoveSelectedCompanionApp))]
    private void RemoveSelectedCompanionApp()
    {
        if (SelectedCompanionAppEntry == null)
            return;

        CompanionAppEntries.Remove(SelectedCompanionAppEntry);
        SelectedCompanionAppEntry = null;
    }

    private bool CanRemoveSelectedCompanionApp() =>
        SelectedCompanionAppEntry != null;

    [RelayCommand]
    private void OpenGitHub() =>
        externalLaunchService.OpenURL(Links.REPO_URL);

    [RelayCommand(CanExecute = nameof(CanOpenGamePathCommand))]
    private void OpenOriginalLauncher()
    {
        var gamePath = !string.IsNullOrWhiteSpace(GamePath) ?
                           new DirectoryInfo(GamePath) :
                           settingsStore.Settings.Game.GamePath;

        if (gamePath == null)
            return;

        GameHelpers.StartOfficialLauncher(gamePath);
    }

    private bool CanOpenGamePathCommand() =>
        !string.IsNullOrWhiteSpace(GamePath);

    [RelayCommand]
    private void OpenAdvancedSettings() =>
        dialogService.ShowAdvancedSettings();

    public void OpenLicense() =>
        externalLaunchService.OpenPath(Path.Combine(appPaths.ResourcesPath, "LICENSE.txt"));

    public void OpenChangelog()
    {
        var version = AppUtil.GetAssemblyVersion();
        if (!string.IsNullOrWhiteSpace(version))
            dialogService.ShowChangelog(version);
    }

    public void OpenSharedDeviceProfile() =>
        dialogService.ShowSharedDeviceProfileSettings();

    public void OpenFirstTimeSetup()
    {
        if (!dialogService.ShowFirstTimeSetup(out _))
            return;

        ReloadFromSettings();
        ThemeManager.Apply(SelectedAppearanceMode, SelectedThemeAccent);
    }

    public void ReloadFromSettings()
    {
        var settings  = settingsStore.Settings;
        var patchPath = AppPaths.ResolvePatchPath(settings.Game.PatchPath, appPaths.RoamingPath);

        isReloading = true;
        try
        {
            GamePath   = settings.Game.GamePath?.FullName ?? string.Empty;
            PatchPath  = patchPath.FullName;
            WeGamePath = settings.Game.WeGamePath?.FullName ?? string.Empty;

            AskBeforePatching                           = settings.Patch.AskBeforePatchInstall;
            ExitLauncherAfterGameExit                   = settings.Game.ExitLauncherWhenGameExit;
            KeepPatches                                 = settings.Patch.KeepPatches;
            AutoLoginToLastAccount                      = settings.Login.AutoLoginToLastAccount;
            RequireDeviceProfileSetupForNewAccountLogin = settings.Login.RequireDeviceProfileSetupForNewLogin;
            RequireDeviceProfileSetupForQRCodeLogin     = settings.Login.RequireDeviceProfileSetupForQRCodeLogin;
            DalamudInjectionDelayMs                     = settings.Dalamud.InjectionDelayMS;
            ManualInjectDelayMs                         = settings.Dalamud.ManualInjectDelayMs;
            EnableHooks                                 = settings.Dalamud.Enabled;
            LaunchArgs                                  = settings.Game.AdditionalLaunchArgs ?? string.Empty;
            DpiAwarenessIndex                           = (int)settings.Game.DPIAwareness;
            VersionLabelText                            = $"XIVLauncher - v{AppUtil.GetAssemblyVersion()}";
            CommitLabelText                             = $"{AppUtil.GetGitHash()}";
            SpeedLimitMb                                = (decimal)settings.Patch.SpeedLimitBytes / BYTES_TO_MB;
            SelectedCredType                            = credentialService.CurrentCredType;
            SelectedAppearanceMode                      = settings.UI.AppearanceMode;
            SelectedThemeAccent                         = settings.UI.Accent;
        }
        finally
        {
            isReloading = false;
        }

        ReplaceCompanionAppEntries(settings.CompanionApp.CompanionAppList ?? []);
        RefreshGamePathWarning(GamePath);
        _ = RefreshCredTypeOptionsAsync();
    }

    public void RevertThemePreview()
    {
        var ui = settingsStore.Settings.UI;

        isReloading = true;
        try
        {
            SelectedAppearanceMode = ui.AppearanceMode;
            SelectedThemeAccent    = ui.Accent;
        }
        finally
        {
            isReloading = false;
        }

        ThemeManager.Apply(ui.AppearanceMode, ui.Accent);
    }

    public async Task<bool> SaveToSettingsAsync()
    {
        var selectedAppearanceMode = SelectedAppearanceMode;
        var selectedThemeAccent    = SelectedThemeAccent;

        if (string.Equals(GamePath,   PatchPath, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(WeGamePath, PatchPath, StringComparison.OrdinalIgnoreCase))
        {
            await dialogService.ShowErrorAsync(DialogMessages.GAME_AND_PATCH_PATH_SAME, "错误").ConfigureAwait(true);
            return false;
        }

        if (!string.IsNullOrWhiteSpace(WeGamePath) &&
            (!WeGamePathValidator.IsValidGameRoot(WeGamePath) ||
             !WeGamePathValidator.IsValidSdologinDir(WeGamePathValidator.DeriveSdologinDir(WeGamePath))))
        {
            await dialogService.ShowErrorAsync(DialogMessages.INVALID_WEGAME_PATH, "错误").ConfigureAwait(true);
            return false;
        }

        var gamePath = !string.IsNullOrWhiteSpace(GamePath) ?
                           new DirectoryInfo(GamePath) :
                           null;
        var patchPath = !string.IsNullOrWhiteSpace(PatchPath) ?
                            new DirectoryInfo(PatchPath) :
                            null!;
        var companionAppEntries = CompanionAppEntries.ToList();
        var dpiAwareness        = (DPIAwareness)DpiAwarenessIndex;
        var speedLimitBytes     = (long)((SpeedLimitMb ?? 0) * BYTES_TO_MB);

        var requestedCredType   = SelectedCredType;
        var credTypeApplyResult = await accountService.ChangeCredTypeAsync(requestedCredType);

        if (!credTypeApplyResult.Succeeded)
        {
            SelectedCredType = credentialService.CurrentCredType;
            await RefreshCredTypeOptionsAsync();
            await dialogService.ShowWarningAsync
            (
                credTypeApplyResult.UserMessage ?? $"切换到 {requestedCredType.GetDisplayName()} 失败，请稍后重试。"
            ).ConfigureAwait(true);
            return false;
        }

        settingsStore.Update
        (settings =>
            {
                settings.Game.GamePath                                 = gamePath;
                settings.Game.PatchPath                                = patchPath;
                settings.CompanionApp.CompanionAppList                 = companionAppEntries;
                settings.Patch.AskBeforePatchInstall                   = AskBeforePatching;
                settings.Game.ExitLauncherWhenGameExit                 = ExitLauncherAfterGameExit;
                settings.Patch.KeepPatches                             = KeepPatches;
                settings.Login.AutoLoginToLastAccount                  = AutoLoginToLastAccount;
                settings.Login.RequireDeviceProfileSetupForNewLogin    = RequireDeviceProfileSetupForNewAccountLogin;
                settings.Login.RequireDeviceProfileSetupForQRCodeLogin = RequireDeviceProfileSetupForQRCodeLogin;
                settings.Dalamud.Enabled                               = EnableHooks;
                settings.Dalamud.InjectionDelayMS                      = DalamudInjectionDelayMs ?? 0;
                settings.Dalamud.ManualInjectDelayMs                   = ManualInjectDelayMs     ?? 0;
                settings.Dalamud.LoadMethod                            = DalamudLoadMethod.EntryPoint;
                settings.Game.AdditionalLaunchArgs                     = LaunchArgs;
                settings.Game.DPIAwareness                             = dpiAwareness;
                settings.Patch.SpeedLimitBytes                         = speedLimitBytes;
                settings.Game.WeGamePath = string.IsNullOrWhiteSpace(WeGamePath) ?
                                               null :
                                               new DirectoryInfo(WeGamePath);
                settings.Account.CredType = credTypeApplyResult.AppliedCredType;
                settings.UI.AppearanceMode = selectedAppearanceMode;
                settings.UI.Accent         = selectedThemeAccent;
            }
        );

        SelectedCredType = credTypeApplyResult.AppliedCredType;

        SettingsSaved?.Invoke(this, EventArgs.Empty);
        return true;
    }

    private void InitializeCredTypeOptions() =>
        ReplaceCredTypeOptions(BuildCredTypeOptions(true));

    private async Task RefreshCredTypeOptionsAsync()
    {
        bool isWindowsHelloSupported;

        try
        {
            isWindowsHelloSupported = await credentialService.IsCredTypeSupportedAsync(CredType.WindowsHello);
        }
        catch
        {
            // ignored
            isWindowsHelloSupported = true;
        }

        ReplaceCredTypeOptions(BuildCredTypeOptions(isWindowsHelloSupported));

        if (!CredTypeOptions.Any(option => option.Value == SelectedCredType && option.IsEnabled))
            SelectedCredType = credentialService.CurrentCredType;
    }

    private void ReplaceCredTypeOptions
    (
        IEnumerable<CredTypeOptionItem> options
    )
    {
        CredTypeOptions.Clear();

        foreach (var option in options)
            CredTypeOptions.Add(option);

        SyncSelectedCredTypeOption(SelectedCredType);
    }

    private void SyncSelectedCredTypeOption
    (
        CredType credType
    )
    {
        var selectedOption = CredTypeOptions.FirstOrDefault(option => option.Value == credType);

        if (!EqualityComparer<CredTypeOptionItem?>.Default.Equals(SelectedCredTypeOption, selectedOption))
            SelectedCredTypeOption = selectedOption;
    }

    private static IReadOnlyList<CredTypeOptionItem> BuildCredTypeOptions
    (
        bool isWindowsHelloSupported
    ) =>
    [
        new(CredType.NoEncryption, "无加密（不推荐）", true),
        new(CredType.WindowsCredManager, "系统凭据管理器", true),
        new
        (
            CredType.WindowsHello,
            isWindowsHelloSupported ?
                "Windows Hello" :
                "Windows Hello（当前设备不可用）",
            isWindowsHelloSupported
        )
    ];

    private void ReplaceCompanionAppEntries
    (
        IEnumerable<CompanionAppEntry> entries
    )
    {
        CompanionAppEntries.Clear();
        foreach (var entry in entries)
            CompanionAppEntries.Add(entry);
    }

    private void RefreshGamePathWarning
    (
        string gamePath
    )
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(gamePath) && !GameHelpers.LetChoosePath(gamePath))
                GamePathWarningMessage = "请选择游戏根目录，不要直接选到 Game 或 boot 子目录";
            else
                GamePathWarningMessage = string.Empty;
        }
        catch
        {
            GamePathWarningMessage = string.Empty;
        }
    }

    public event EventHandler? SettingsSaved;

    public sealed record CredTypeOptionItem
    (
        CredType Value,
        string   Display,
        bool     IsEnabled
    );
}
