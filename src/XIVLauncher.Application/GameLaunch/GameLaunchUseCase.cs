using System.ComponentModel;
using System.Diagnostics;
using Serilog;
using XIVLauncher.Accounts;
using XIVLauncher.Accounts.DeviceProfiles;
using XIVLauncher.Application.Diagnostics;
using XIVLauncher.Application.GameClientFiles;
using XIVLauncher.Core;
using XIVLauncher.Core.Constants;
using XIVLauncher.Dalamud;
using XIVLauncher.Game;
using XIVLauncher.Game.CompanionApp;
using XIVLauncher.Game.Exceptions;
using XIVLauncher.GamePatch.Update;
using XIVLauncher.Login.Channels;
using XIVLauncher.Login.Client;
using XIVLauncher.Login.Exceptions;
using XIVLauncher.Login.Models;
using XIVLauncher.Settings;

namespace XIVLauncher.Application.GameLaunch;

public sealed class GameLaunchUseCase
(
    ISettingsStore           settingsStore,
    IAccountService          accountService,
    IGameLauncher            gameLauncher,
    DalamudLaunchCoordinator dalamudLaunchCoordinator,
    CompanionAppCoordinator  companionAppCoordinator,
    IDiagnosticsService      diagnosticsService,
    GameClientFileUseCase    gameClientFileUseCase,
    GameUpdateMonitorService gameUpdateMonitorService,
    IGameLaunchPresenter     presenter
) : IGameLaunchUseCase
{
    private static readonly string[] GameProcessNames = ["ffxiv_dx11", "ffxiv"];

    public async Task<FFXIVProcess?> StartGameAsync
    (
        GameLaunchContext context,
        bool              forceNoDalamud,
        bool              noThird,
        bool              noPlugins,
        CancellationToken cancellationToken = default
    )
    {
        var loginResult = context.LoginResult;
        var gamePath    = settingsStore.Settings.Game.GetGamePath(context.AccountType);

        if (gamePath?.Exists != true)
        {
            await presenter.ShowMessageAsync
            (
                AppBranding.LAUNCHER_TITLE,
                "当前账号渠道的游戏目录无效, 请在设置中重新选择",
                GameLaunchMessageKind.Error
            ).ConfigureAwait(false);
            return null;
        }

        if (!await EnsureFreshSessionIDAsync(context).ConfigureAwait(false))
            return null;

        GameServerEndpoint serverEndpoint;

        try
        {
            serverEndpoint = await GameServerEndpoint.ResolveAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Error(ex, "[GameLaunch] 获取服务器信息失败");
            await presenter.ShowMessageAsync
            (
                AppBranding.LAUNCHER_TITLE,
                "获取服务器信息失败, 无法启动游戏",
                GameLaunchMessageKind.Error
            ).ConfigureAwait(false);
            return null;
        }

        var stopwatch = Stopwatch.StartNew();
        var dalamudSession = dalamudLaunchCoordinator.CreateSession
        (
            gamePath,
            settingsStore.Settings.Dalamud.LoadMethod,
            (int)settingsStore.Settings.Dalamud.InjectionDelayMS,
            noPlugins,
            noThird
        );

        var dalamudOk = false;

        if (settingsStore.Settings.Dalamud.Enabled && !forceNoDalamud)
        {
            var compatibilityOutcome = dalamudLaunchCoordinator.CheckCompatibility();

            if (!compatibilityOutcome.IsCompatible)
            {
                if (!string.IsNullOrEmpty(compatibilityOutcome.ErrorMessage))
                {
                    await presenter.ShowMessageAsync
                    (
                        AppBranding.LAUNCHER_TITLE,
                        compatibilityOutcome.ErrorMessage,
                        GameLaunchMessageKind.Warning
                    ).ConfigureAwait(false);
                }
            }
            else
            {
                var prepareOutcome = await dalamudLaunchCoordinator.TryUpdateAsync(dalamudSession, gamePath, true).ConfigureAwait(false);

                if (prepareOutcome is { Result: DalamudPrepareResult.Failed, ErrorMessage: not null })
                {
                    var shouldContinue = await presenter.ConfirmContinueWithoutDalamudAsync
                                         (
                                             prepareOutcome.ErrorMessage
                                         ).ConfigureAwait(false);

                    if (!shouldContinue)
                        return null;
                }

                dalamudOk = prepareOutcome.Result == DalamudPrepareResult.Ok;
            }
        }

        var dotnetRuntimePath = dalamudLaunchCoordinator.RuntimeDirectory;
        stopwatch.Stop();

        if (stopwatch.Elapsed > TimeSpan.FromMinutes(5))
        {
            await presenter.ShowMessageAsync
            (
                AppBranding.LAUNCHER_TITLE,
                "会话已过期,请重新登录",
                GameLaunchMessageKind.Warning
            ).ConfigureAwait(false);
            return null;
        }

        using var gameSessionListener = dalamudOk ?
                                            await StartGameSessionListenerAsync(loginResult.OAuthLogin!).ConfigureAwait(false) :
                                            null;

        var launched = gameLauncher.LaunchGame
        (
            StartGame,
            loginResult.OAuthLogin!.SessionID,
            loginResult.OAuthLogin!.SndaID,
            gameSessionListener?.Port ?? 0,
            serverEndpoint,
            settingsStore.Settings.Game.AdditionalLaunchArgs,
            gamePath,
            settingsStore.Settings.Game.EncryptArgumentsV2,
            settingsStore.Settings.Game.DPIAwareness
        );

        await diagnosticsService.LogTroubleshootingAsync(gamePath, cancellationToken).ConfigureAwait(false);

        if (launched == null)
        {
            Log.Information("游戏进程为空");
            presenter.SetLoggingIn(false);
            return null;
        }

        CompanionAppManager? companionAppManager = null;

        try
        {
            companionAppManager = companionAppCoordinator.StartCompanionApps(launched.ProcessID);
        }
        catch (Exception ex)
        {
            await presenter.ShowCompanionAppFailureAsync(ex).ConfigureAwait(false);
            presenter.SetLoggingIn(false);
        }

        Log.Debug("等待游戏进程退出");

        try
        {
            if (dalamudOk)
            {
                await RestartMonitor.MonitorAsync
                                    (
                                        launched,
                                        new RestartMonitor.RestartOptions
                                        (
                                            forceNoDalamud,
                                            noThird,
                                            noPlugins
                                        ),
                                        options => StartGameAsync
                                        (
                                            context,
                                            options.ForceNoDalamud,
                                            options.NoThirdPlugins,
                                            options.NoPlugins,
                                            cancellationToken
                                        ),
                                        () => gameSessionListener?.Dispose(),
                                        cancellationToken
                                    )
                                    .ConfigureAwait(false);
            }
            else
            {
                await launched.UnderlyingProcess.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            companionAppCoordinator.StopCompanionApps(launched.ProcessID, companionAppManager);
        }

        Log.Verbose("游戏进程已退出");
        return launched;

        Process? StartGame
        (
            GameStartRequest request
        )
        {
            Log.Information("Game Exe:{ExePath}", request.EXEPath);

            if (dalamudOk)
            {
                var compat = "RunAsInvoker ";
                compat += request.DpiAwareness switch
                {
                    DPIAwareness.Aware   => "HighDPIAware",
                    DPIAwareness.Unaware => "DPIUnaware",
                    _                    => throw new ArgumentOutOfRangeException(null, request.DpiAwareness, "未知的 DPI 感知级别")
                };
                request.Environment.Add("__COMPAT_LAYER", compat);

                var previousDalamudRuntime = Environment.GetEnvironmentVariable("DALAMUD_RUNTIME");

                if (string.IsNullOrWhiteSpace(previousDalamudRuntime))
                    request.Environment.Add("DALAMUD_RUNTIME", dotnetRuntimePath.FullName);

                var previousDotnetRoot = Environment.GetEnvironmentVariable("DOTNET_ROOT");

                if (string.IsNullOrWhiteSpace(previousDotnetRoot))
                    request.Environment.Add("DOTNET_ROOT", dotnetRuntimePath.FullName);

                var previousDotnetLookup = Environment.GetEnvironmentVariable("DOTNET_MULTILEVEL_LOOKUP");

                if (string.IsNullOrWhiteSpace(previousDotnetLookup))
                    request.Environment.Add("DOTNET_MULTILEVEL_LOOKUP", "0");

                return dalamudSession.LaunchGame(new FileInfo(request.EXEPath), request.Arguments, request.Environment);
            }

            return NativeACLFix.LaunchGame
            (
                request.WorkingDirectory,
                request.EXEPath,
                request.Arguments,
                request.Environment,
                request.DpiAwareness,
                process =>
                {
                    var argFix = new GameArgumentInterop.Fixer(process);
                    argFix.Fix();
                }
            );
        }
    }

    public async Task<bool> LaunchGameWithRetryLoopAsync
    (
        GameLaunchContext context,
        LoginAfterAction  action,
        CancellationToken cancellationToken = default
    )
    {
        var loginResult = context.LoginResult;
        var gamePath    = settingsStore.Settings.Game.GetGamePath(context.AccountType);

        if (gamePath?.Exists != true)
        {
            await presenter.ShowMessageAsync
            (
                AppBranding.LAUNCHER_TITLE,
                "当前账号渠道的游戏目录无效, 请在设置中重新选择",
                GameLaunchMessageKind.Error
            ).ConfigureAwait(false);
            return false;
        }

        if (loginResult.State != LoginState.Ok)
        {
            Log.Error("[GameLaunch] LaunchGameWithRetryLoop: loginResult.State should have been LoginState.Ok ({LoginState})", loginResult.State);
            await presenter.ShowMessageAsync
            (
                AppBranding.LAUNCHER_TITLE,
                "XIVLauncher 发生错误，请稍后重试。若持续发生，请上报反馈。\n\n发生了不可能发生的事情",
                GameLaunchMessageKind.Error
            ).ConfigureAwait(false);
            return false;
        }

        try
        {
            var checkResult = await GameUpdater.Check
                              (
                                  gamePath,
                                  false,
                                  cancellationToken
                              ).ConfigureAwait(false);

            if (checkResult.NeedsUpdate)
            {
                if (!await ConfirmGamePatchInstallAsync().ConfigureAwait(false))
                    return false;

                if (!await InstallGamePatchCoreAsync(false, context.AccountType, cancellationToken).ConfigureAwait(false))
                {
                    Log.Error("patchSuccess != true");
                    return false;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[GameLaunch] 启动前补丁检查失败");
            await presenter.ShowMessageAsync
            (
                AppBranding.LAUNCHER_TITLE,
                $"检查游戏更新时发生错误，请稍后重试\n\n{ex.Message}",
                GameLaunchMessageKind.Error
            ).ConfigureAwait(false);
            return false;
        }

        presenter.HideLauncher();

        while (true)
        {
            List<Exception> exceptions = [];

            try
            {
                var oauthLogin = loginResult.OAuthLogin;

                if (oauthLogin == null || string.IsNullOrEmpty(oauthLogin.SndaID))
                {
                    Log.Error("[GameLaunch] SNDAID 为空，取消登录");
                    await presenter.ShowMessageAsync
                    (
                        AppBranding.LAUNCHER_TITLE,
                        "登录异常: SNDAID 为空",
                        GameLaunchMessageKind.Error
                    ).ConfigureAwait(false);
                    return false;
                }

                using var process = await StartGameAsync
                                    (
                                        context,
                                        action == LoginAfterAction.StartWithoutDalamud,
                                        action == LoginAfterAction.StartWithoutThird,
                                        action == LoginAfterAction.StartWithoutPlugins,
                                        cancellationToken
                                    ).ConfigureAwait(false);

                if (process == null)
                    return false;

                if (process.ExitCode is not (0 or 0x12345678) && settingsStore.Settings.Game.TreatNonZeroExitCodeAsFailure)
                {
                    var exitChoice = await presenter.ConfirmRestartAfterAbnormalExitAsync((uint)process.ExitCode).ConfigureAwait(false);

                    switch (exitChoice)
                    {
                        case GameExitChoice.Restart:
                            continue;

                        case GameExitChoice.Close:
                            break;

                        case GameExitChoice.DontAskAgain:
                            settingsStore.Update(settings => settings.Game.TreatNonZeroExitCodeAsFailure = false);
                            break;
                    }
                }

                return true;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return false;
            }
            catch (AggregateException ex)
            {
                Log.Error(ex, "[GameLaunch] 尝试处理登录结果时出现一个或多个异常");

                var innerException = ex.Flatten().InnerException;

                if (innerException != null)
                    exceptions.Add(innerException);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "[GameLaunch] 尝试处理登录结果时出现异常");
                exceptions.Add(ex);
            }

            var failures      = BuildLaunchFailures(exceptions);
            var failureChoice = await presenter.ShowLaunchFailuresAsync(failures).ConfigureAwait(false);

            switch (failureChoice)
            {
                case GameLaunchFailureChoice.Retry:
                    continue;

                case GameLaunchFailureChoice.Close:
                    return false;

                case GameLaunchFailureChoice.TerminateProcessesAndRetry:
                    TerminateRunningGameProcesses();

                    try
                    {
                        await Task.Delay(1000, cancellationToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        return false;
                    }

                    continue;
            }
        }
    }

    public Task<bool> InstallGamePatchAsync
    (
        bool              confirmInstallation,
        CancellationToken cancellationToken = default
    )
    {
        var accountType = gameUpdateMonitorService.AccountTypeProvider?.Invoke() ??
                          accountService.CurrentAccount?.AccountType ?? settingsStore.Settings.Login.SelectedLoginType.ToAccountType(XIVAccountType.Sdo);

        return InstallGamePatchCoreAsync
        (
            confirmInstallation,
            accountType,
            cancellationToken
        );
    }

    private async Task<bool> InstallGamePatchCoreAsync
    (
        bool              confirmInstallation,
        XIVAccountType    accountType,
        CancellationToken cancellationToken
    )
    {
        if (confirmInstallation && !await ConfirmGamePatchInstallAsync().ConfigureAwait(false))
            return false;

        await gameUpdateMonitorService.BeginUpdateAsync().ConfigureAwait(false);
        var succeeded = false;

        try
        {
            var result = await gameClientFileUseCase.RunAsync
                         (
                             GameClientFileTaskKind.Update,
                             accountType,
                             cancellationToken
                         ).ConfigureAwait(false);
            succeeded = result.Status == GameClientFileTaskResultStatus.Success;

            if (succeeded)
                presenter.RefreshGameVersion();

            return succeeded;
        }
        finally
        {
            gameUpdateMonitorService.CompleteUpdate(succeeded);
        }
    }

    /// <summary>
    ///     启动游戏前实时换取一张全新的 session ticket。
    ///     ticket 单次有效且与登录时所连大区绑定，游戏外跨大区或进程重启后旧 ticket 会失效，
    ///     因此每次启动都必须用持久 TGT 现取，而非复用上次启动缓存的值。
    /// </summary>
    private async Task<bool> EnsureFreshSessionIDAsync
    (
        GameLaunchContext context
    )
    {
        var oauthLogin = context.LoginResult.OAuthLogin;

        if (oauthLogin == null)
            return true;

        if (!string.IsNullOrEmpty(oauthLogin.TGT) && !string.IsNullOrEmpty(oauthLogin.GUID))
        {
            try
            {
                oauthLogin.SessionID = await GetSessionIDAsync(oauthLogin).ConfigureAwait(false);
                Log.Information("[GameLaunch] 已通过 TGT 实时获取 session ticket: {SessionID}", oauthLogin.SessionID[..Math.Min(8, oauthLogin.SessionID.Length)]);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "[GameLaunch] 通过 TGT 获取 session ticket 失败，登录可能已过期");
                await presenter.ShowMessageAsync
                (
                    AppBranding.LAUNCHER_TITLE,
                    "登录会话已过期，请重新登录",
                    GameLaunchMessageKind.Error
                ).ConfigureAwait(false);
                return false;
            }
        }

        if (string.IsNullOrEmpty(oauthLogin.SessionID))
        {
            Log.Error("[GameLaunch] SessionID 为空且无法通过 TGT 获取，取消登录");
            await presenter.ShowMessageAsync
            (
                AppBranding.LAUNCHER_TITLE,
                "登录异常: SessionID 为空",
                GameLaunchMessageKind.Error
            ).ConfigureAwait(false);
            return false;
        }

        return true;
    }

    /// <summary>
    ///     启动供游戏内插件刷新 session ticket 的监听器, 无 TGT 或监听失败时返回 null, 不影响游戏启动。
    /// </summary>
    private static async Task<GameSessionListener?> StartGameSessionListenerAsync
    (
        OAuthLoginResult oauthLogin
    )
    {
        if (string.IsNullOrEmpty(oauthLogin.TGT) || string.IsNullOrEmpty(oauthLogin.GUID))
            return null;

        GameSessionListener? listener = null;

        try
        {
            listener = new GameSessionListener
            (async () =>
                {
                    try
                    {
                        return await GetSessionIDAsync(oauthLogin).ConfigureAwait(false);
                    }
                    catch (LoginException ex) when (ex.ErrorCode == (int)LoginExceptionCode.OutdatedLoginInfo)
                    {
                        throw new InvalidOperationException("登录会话已过期, 请重新使用 XIVLauncher 登录游戏", ex);
                    }
                }
            );

            if (await listener.StartAsync().ConfigureAwait(false))
                return listener;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[GameLaunch] 启动 session ticket 监听器时发生异常");
        }

        Log.Error("[GameLaunch] session ticket 监听器未能启动, 本次游戏内无法刷新 session ticket");
        listener?.Dispose();
        return null;
    }

    /// <summary>
    ///     使用 TGT 换取 session ticket, 返回值必定非空。
    /// </summary>
    private static async Task<string> GetSessionIDAsync
    (
        OAuthLoginResult oauthLogin
    )
    {
        var deviceProfile = oauthLogin.DeviceProfile ?? FakeMachineInfo.CreateSnapshot();
        var loginContext  = new LoginChannelContext(deviceProfile);
        var sessionID     = await loginContext.GetSessionIDAsync(oauthLogin.TGT!, oauthLogin.GUID!).ConfigureAwait(false);

        return string.IsNullOrWhiteSpace(sessionID) ?
                   throw new InvalidOperationException("登录服务器返回的 session ticket 为空") :
                   sessionID;
    }

    private async Task<bool> ConfirmGamePatchInstallAsync()
    {
        if (!settingsStore.Settings.Patch.AskBeforePatchInstall)
            return true;

        return await presenter.ConfirmGamePatchInstallAsync().ConfigureAwait(false);
    }

    private static List<GameLaunchFailure> BuildLaunchFailures
    (
        IReadOnlyList<Exception> exceptions
    )
    {
        List<GameLaunchFailure> failures = [];

        foreach (var exception in exceptions)
        {
            switch (exception)
            {
                case DalamudRunnerException:
                case GameExitedException:
                    var count = CountRunningGameProcesses();

                    if (count >= 2)
                    {
                        failures.Add
                        (
                            new GameLaunchFailure
                            (
                                "默认情况下无法启动两个以上游戏进程",
                                $"请检查是否存在尚未正常关闭的游戏进程 (当前: {count})",
                                null,
                                true
                            )
                        );
                    }
                    else
                    {
                        failures.Add
                        (
                            new GameLaunchFailure
                            (
                                "XIVLauncher 无法正确启动游戏",
                                null,
                                null
                            )
                        );
                    }

                    break;

                case TimeoutException:
                    failures.Add
                    (
                        new GameLaunchFailure
                        (
                            "游戏启动超时",
                            null,
                            null
                        )
                    );
                    break;

                case BinaryNotPresentException:
                    failures.Add
                    (
                        new GameLaunchFailure
                        (
                            "找不到游戏可执行文件",
                            "可能需要重新安装游戏",
                            null
                        )
                    );
                    break;

                case IOException:
                    failures.Add
                    (
                        new GameLaunchFailure
                        (
                            "无法找到游戏文件",
                            "请检查游戏路径设置情况",
                            exception.ToString()
                        )
                    );
                    break;

                case Win32Exception win32Exception:
                    failures.Add
                    (
                        new GameLaunchFailure
                        (
                            $"未知错误 (0x{(uint)win32Exception.HResult:X8}: {win32Exception.Message})",
                            null,
                            exception.ToString()
                        )
                    );
                    break;

                default:
                    failures.Add
                    (
                        new GameLaunchFailure
                        (
                            $"未知错误 ({exception.Message})",
                            null,
                            exception.ToString()
                        )
                    );
                    break;
            }
        }

        return failures;
    }

    private static int CountRunningGameProcesses()
    {
        var count = 0;

        foreach (var processName in GameProcessNames)
        {
            foreach (var process in Process.GetProcessesByName(processName))
            {
                count++;
                process.Dispose();
            }
        }

        return count;
    }

    private static void TerminateRunningGameProcesses()
    {
        for (var pass = 0; pass < 8; pass++)
        {
            var allKilled = true;

            foreach (var processName in GameProcessNames)
            {
                foreach (var process in Process.GetProcessesByName(processName))
                {
                    allKilled = false;

                    try
                    {
                        process.Kill();
                    }
                    catch (Exception killException)
                    {
                        Log.Warning(killException, "结束进程失败 (PID={ProcessId}, name={ProcessName})", process.Id, process.ProcessName);
                    }
                    finally
                    {
                        process.Dispose();
                    }
                }
            }

            if (allKilled)
                break;
        }
    }
}
