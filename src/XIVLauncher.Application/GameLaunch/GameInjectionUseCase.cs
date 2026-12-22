using System.Diagnostics;
using XIVLauncher.Application.Diagnostics;
using XIVLauncher.Core.Constants;
using XIVLauncher.Core.Utilities;
using XIVLauncher.Dalamud;
using XIVLauncher.Settings;

namespace XIVLauncher.Application.GameLaunch;

public sealed class GameInjectionUseCase
(
    ISettingsStore           settingsStore,
    DalamudLaunchCoordinator dalamudLaunchCoordinator,
    IDiagnosticsService      diagnosticsService,
    IGameInjectionPresenter  presenter
)
{
    public async Task<bool> InjectGameAsync
    (
        int               gamePID,
        bool              noThird           = false,
        bool              noPlugins         = false,
        CancellationToken cancellationToken = default
    )
    {
        using var gameProcess = Process.GetProcessById(gamePID);

        if (gameProcess.HasExited)
        {
            await presenter.ShowMessageAsync
            (
                AppBranding.LAUNCHER_TITLE,
                "游戏进程已经退出, 注入失败",
                GameLaunchMessageKind.Error
            ).ConfigureAwait(false);
            return false;
        }

        var gameExecutablePath = PlatformHelpers.GetProcessExecutablePath(gameProcess);
        var gameExecutableDir = gameExecutablePath == null ?
                                    null :
                                    Path.GetDirectoryName(gameExecutablePath);
        var gamePath = gameExecutableDir == null ?
                           null :
                           new DirectoryInfo(gameExecutableDir).Parent;

        if (gamePath?.Exists != true)
        {
            await presenter.ShowMessageAsync
            (
                AppBranding.LAUNCHER_TITLE,
                "无法解析游戏目录, 注入失败",
                GameLaunchMessageKind.Error
            ).ConfigureAwait(false);
            return false;
        }

        var compatibilityOutcome = dalamudLaunchCoordinator.CheckCompatibility();

        if (!compatibilityOutcome.IsCompatible)
        {
            if (!string.IsNullOrEmpty(compatibilityOutcome.ErrorMessage))
            {
                if (compatibilityOutcome.FailureKind == DalamudCompatibilityFailureKind.MissingRedists)
                {
                    await presenter.ShowMissingRedistsWarningAsync
                    (
                        AppBranding.LAUNCHER_TITLE,
                        compatibilityOutcome.ErrorMessage
                    ).ConfigureAwait(false);
                }
                else
                {
                    await presenter.ShowMessageAsync
                    (
                        AppBranding.LAUNCHER_TITLE,
                        compatibilityOutcome.ErrorMessage,
                        GameLaunchMessageKind.Warning
                    ).ConfigureAwait(false);
                }
            }

            return false;
        }

        var dalamudSession = dalamudLaunchCoordinator.CreateSession
        (
            gamePath,
            DalamudLoadMethod.EntryPoint,
            (int)settingsStore.Settings.Dalamud.InjectionDelayMS,
            noPlugins,
            noThird
        );
        var prepareOutcome = await dalamudLaunchCoordinator.TryUpdateAsync(dalamudSession, gamePath, true).ConfigureAwait(false);

        await diagnosticsService.LogTroubleshootingAsync(gamePath, cancellationToken).ConfigureAwait(false);

        if (prepareOutcome.Result == DalamudPrepareResult.Failed)
        {
            if (prepareOutcome.ErrorMessage != null)
                await presenter.ShowWarningAsync($"{prepareOutcome.ErrorMessage}\n游戏将照常启动, 但无法使用 Dalamud").ConfigureAwait(false);

            await presenter.ShowMessageAsync
            (
                AppBranding.LAUNCHER_TITLE,
                "Dalamud 尚未准备完成, 注入失败",
                GameLaunchMessageKind.Error
            ).ConfigureAwait(false);
            return false;
        }

        dalamudSession.InjectGame(gamePID, noPlugins);
        return true;
    }
}
