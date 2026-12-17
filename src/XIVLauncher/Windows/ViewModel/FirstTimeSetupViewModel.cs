using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using XIVLauncher.Core;
using XIVLauncher.Core.Constants;
using XIVLauncher.Core.Utilities;
using XIVLauncher.Login.WeGame;
using XIVLauncher.Settings;
using XIVLauncher.Themes;
using XIVLauncher.Windows.Dialogs;
using XIVLauncher.Windows.Services;

namespace XIVLauncher.Windows.ViewModel;

internal sealed partial class FirstTimeSetupViewModel : ObservableObject
{
    [ObservableProperty]
    public partial string GamePath { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string WeGamePath { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string PatchPath { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool EnableDalamud { get; set; } = true;

    [ObservableProperty]
    public partial int CurrentStepIndex { get; set; }

    public bool WasCompleted { get; private set; }

    private readonly AppPaths         appPaths;
    private readonly IDialogService   dialogService;
    private readonly ISettingsStore   settingsStore;
    private readonly IShortcutService shortcutService;

    public FirstTimeSetupViewModel
    (
        IDialogService   dialogService,
        IShortcutService shortcutService,
        ISettingsStore   settingsStore,
        AppPaths         appPaths
    )
    {
        this.appPaths        = appPaths;
        this.dialogService   = dialogService;
        this.shortcutService = shortcutService;
        this.settingsStore   = settingsStore;

        var detectedGamePath = AppPaths.DetectGamePath();
        var settings         = settingsStore.Settings;

        GamePath = settings.Game.GamePath?.FullName ??
                   (GameHelpers.IsValidGamePath(detectedGamePath) ?
                        detectedGamePath :
                        string.Empty);
        WeGamePath = settings.Game.WeGamePath?.FullName ?? string.Empty;
        PatchPath  = AppPaths.ResolvePatchPath(settings.Game.PatchPath, appPaths.RoamingPath).FullName;
    }

    [RelayCommand]
    public async Task MoveNextAsync()
    {
        switch (CurrentStepIndex)
        {
            case 0:
                if (!await ValidatePathsAsync().ConfigureAwait(true))
                    return;

                CurrentStepIndex++;
                return;

            case 1:
                settingsStore.Update
                (settings =>
                    {
                        settings.Game.GamePath = string.IsNullOrWhiteSpace(GamePath) ?
                                                     null :
                                                     new DirectoryInfo(GamePath);
                        settings.Game.WeGamePath = string.IsNullOrWhiteSpace(WeGamePath) ?
                                                       null :
                                                       new DirectoryInfo(WeGamePath);
                        settings.Game.PatchPath  = new DirectoryInfo(PatchPath);
                        settings.Dalamud.Enabled = EnableDalamud;
                    }
                );

                EnsureDesktopShortcut();
                WasCompleted = true;
                CloseRequested?.Invoke(this, EventArgs.Empty);
                return;

            default:
                return;
        }
    }

    [RelayCommand]
    public void MoveBack()
    {
        if (CurrentStepIndex > 0)
            CurrentStepIndex--;
    }

    public void EnsureDesktopShortcut()
    {
        try
        {
            var desktop      = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            var launcherPath = AppPaths.ResolveExecutablePath();
            var iconPath     = ThemeManager.ResolveShortcutIconPath(appPaths.RoamingPath, launcherPath);

            shortcutService.CreateShortcut(desktop, AppBranding.LAUNCHER_TITLE, launcherPath, iconLocation: iconPath);
        }
        catch (Exception)
        {
            _ = dialogService.ShowWarningAsync($"{DialogMessages.CREATE_SHORTCUT_FAILED} 如有需要请稍后手动创建。");
        }
    }

    private async Task<bool> ValidatePathsAsync()
    {
        if (string.IsNullOrWhiteSpace(GamePath) && string.IsNullOrWhiteSpace(WeGamePath))
        {
            await dialogService.ShowErrorAsync("请至少选择一个游戏目录。", "错误").ConfigureAwait(true);

            return false;
        }

        if (!string.IsNullOrWhiteSpace(GamePath) && !await ValidateGamePathAsync().ConfigureAwait(true))
            return false;

        if (!string.IsNullOrWhiteSpace(WeGamePath) &&
            (!WeGamePathValidator.IsValidGameRoot(WeGamePath) || !WeGamePathValidator.IsValidSdologinDir(WeGamePathValidator.DeriveSdologinDir(WeGamePath))))
        {
            await dialogService.ShowErrorAsync(DialogMessages.INVALID_WEGAME_PATH, "错误").ConfigureAwait(true);

            return false;
        }

        return await ValidatePatchPathAsync().ConfigureAwait(true);
    }

    private async Task<bool> ValidatePatchPathAsync()
    {
        if (string.IsNullOrWhiteSpace(PatchPath))
        {
            await dialogService.ShowErrorAsync("请选择补丁存储目录。", "错误").ConfigureAwait(true);

            return false;
        }

        DirectoryInfo patchDirectory;

        try
        {
            patchDirectory = new DirectoryInfo(PatchPath);
        }
        catch (Exception)
        {
            await dialogService.ShowErrorAsync("补丁存储目录格式无效，请重新选择。", "错误").ConfigureAwait(true);

            return false;
        }

        var normalizedPatchPath = Path.TrimEndingDirectorySeparator(patchDirectory.FullName);
        var normalizedGamePath = string.IsNullOrWhiteSpace(GamePath) ?
                                     string.Empty :
                                     Path.TrimEndingDirectorySeparator(new DirectoryInfo(GamePath).FullName);
        var normalizedWeGamePath = string.IsNullOrWhiteSpace(WeGamePath) ?
                                       string.Empty :
                                       Path.TrimEndingDirectorySeparator(new DirectoryInfo(WeGamePath).FullName);

        if (string.Equals
                (normalizedGamePath, normalizedPatchPath, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(normalizedWeGamePath, normalizedPatchPath, StringComparison.OrdinalIgnoreCase))
        {
            await dialogService.ShowErrorAsync(DialogMessages.GAME_AND_PATCH_PATH_SAME, "错误").ConfigureAwait(true);

            return false;
        }

        return true;
    }

    private async Task<bool> ValidateGamePathAsync()
    {
        if (!GameHelpers.LetChoosePath(GamePath))
        {
            await dialogService.ShowErrorAsync("请选择游戏根目录，不要直接选到 Game 子目录。", "错误").ConfigureAwait(true);

            return false;
        }

        if (!GameHelpers.IsValidGamePath(GamePath))
        {
            var result = await dialogService.ConfirmAsync
                         (
                             "当前目录中没有检测到游戏安装，是否继续？你也可以稍后登录时再安装游戏。",
                             confirmText: "是",
                             cancelText: "否"
                         ).ConfigureAwait(true);

            if (!result)
                return false;
        }

        if (GamePath.StartsWith('C'))
        {
            var result = await dialogService.ConfirmAsync
                         (
                             "你选择的游戏目录位于 C 盘。XIVLauncherCN 可能无法正常登录，建议将游戏移动到其他磁盘，或以管理员身份运行启动器。是否继续？",
                             confirmText: "是",
                             cancelText: "否",
                             tone: DialogTone.Warning
                         ).ConfigureAwait(true);

            if (!result)
                return false;
        }

        return true;
    }

    public event EventHandler? CloseRequested;
}
