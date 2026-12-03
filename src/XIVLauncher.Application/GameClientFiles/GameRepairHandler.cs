using System.Runtime.CompilerServices;
using Serilog;
using XIVLauncher.Core;
using XIVLauncher.Core.Utilities;
using XIVLauncher.GamePatch.Repair;
using XIVLauncher.Settings;

namespace XIVLauncher.Application.GameClientFiles;

public sealed class GameRepairHandler
{
    private readonly AppPaths                appPaths;
    private readonly GameFreshInstallHandler freshInstallHandler;
    private readonly IGameFileTaskPresenter  presenter;
    private readonly ISettingsStore          settingsStore;

    public GameRepairHandler
    (
        AppPaths                appPaths,
        ISettingsStore          settingsStore,
        IGameFileTaskPresenter  presenter,
        GameFreshInstallHandler freshInstallHandler
    )
    {
        this.appPaths            = appPaths;
        this.settingsStore       = settingsStore;
        this.presenter           = presenter;
        this.freshInstallHandler = freshInstallHandler;
    }

    public async Task<GameClientFileTaskResult> RunAsync
    (
        IGameFileTaskSession session,
        DirectoryInfo?       selectedGamePath,
        CancellationToken    cancellationToken = default
    )
    {
        const string TITLE = "修复游戏文件";

        if (!GameClientFileTaskSupport.TryGetValidGamePath(selectedGamePath, out var gamePath, out var gamePathError))
        {
            if (selectedGamePath != null && !string.IsNullOrWhiteSpace(selectedGamePath.FullName))
            {
                Log.Warning("[GameClientFileTask] 游戏路径不存在, 提示是否安装游戏: {GamePath}", selectedGamePath.FullName);
                var action = await session.WaitForChoiceAsync
                                          (
                                              GameClientFileTaskSupport.CreateChoiceSnapshot(TITLE, "所选游戏目录不存在或尚未安装游戏", "是否下载安装完整游戏?", "开始安装", "关闭")
                                          )
                                          .ConfigureAwait(false);

                if (action == GameClientFileTaskWindowAction.Primary)
                    return await freshInstallHandler.RunAsync(session, selectedGamePath, cancellationToken).ConfigureAwait(false);
            }

            return await GameClientFileTaskSupport.WaitForCloseAsync
                                                  (
                                                      session,
                                                      GameClientFileTaskSupport.CreateFailureSnapshot(TITLE, gamePathError),
                                                      GameClientFileTaskResultStatus.Failed
                                                  )
                                                  .ConfigureAwait(false);
        }

        if (Repository.Ffxiv.IsBaseVer(gamePath))
        {
            Log.Warning("[GameClientFileTask] 当前游戏路径未检测到安装, 提示是否安装游戏");
            var action = await session.WaitForChoiceAsync
                                      (
                                          GameClientFileTaskSupport.CreateChoiceSnapshot(TITLE, "所选路径中没有检测到游戏安装", "是否下载安装完整游戏?", "开始安装", "关闭")
                                      )
                                      .ConfigureAwait(false);

            if (action == GameClientFileTaskWindowAction.Primary)
                return await freshInstallHandler.RunAsync(session, selectedGamePath, cancellationToken).ConfigureAwait(false);

            return await GameClientFileTaskSupport.WaitForCloseAsync
                                                  (
                                                      session,
                                                      GameClientFileTaskSupport.CreateFailureSnapshot(TITLE, "已取消"),
                                                      GameClientFileTaskResultStatus.Cancelled
                                                  )
                                                  .ConfigureAwait(false);
        }

        if (!GameClientFileTaskSupport.TryResolvePatchPath(appPaths, settingsStore, out _, out var patchPathError))
            return await GameClientFileTaskSupport.WaitForCloseAsync
                                                  (
                                                      session,
                                                      GameClientFileTaskSupport.CreateFailureSnapshot(TITLE, patchPathError),
                                                      GameClientFileTaskResultStatus.Failed
                                                  )
                                                  .ConfigureAwait(false);

        if (GameHelpers.CheckIsGameOpen())
            return await GameClientFileTaskSupport.WaitForCloseAsync
                                                  (
                                                      session,
                                                      GameClientFileTaskSupport.CreateFailureSnapshot(TITLE, "官方启动器或游戏正在运行", "请关闭相关进程后重试"),
                                                      GameClientFileTaskResultStatus.Failed
                                                  )
                                                  .ConfigureAwait(false);

        return await RunRepairerAsync(session, gamePath, cancellationToken).ConfigureAwait(false);
    }

    private async Task<GameClientFileTaskResult> RunRepairerAsync
    (
        IGameFileTaskSession session,
        DirectoryInfo        gamePath,
        CancellationToken    cancellationToken
    )
    {
        const string TITLE = "修复游戏文件";

        using var mutex = new Mutex(false, "XivLauncherIsPatching");

        if (!mutex.WaitOne(0, false))
            return await GameClientFileTaskSupport.WaitForCloseAsync
                                                  (
                                                      session,
                                                      GameClientFileTaskSupport.CreateFailureSnapshot(TITLE, "另一实例正在执行游戏更新", "请关闭其他 XIVLauncher 实例后重试"),
                                                      GameClientFileTaskResultStatus.Failed
                                                  )
                                                  .ConfigureAwait(false);

        if (!await presenter.EnsureGameFilesNotInUseAsync(gamePath, _ => "关闭以下进程以修复游戏").ConfigureAwait(false))
            return await GameClientFileTaskSupport.WaitForCloseAsync
                                                  (
                                                      session,
                                                      GameClientFileTaskSupport.CreateCancelledSnapshot(TITLE, "已取消修复"),
                                                      GameClientFileTaskResultStatus.Cancelled
                                                  )
                                                  .ConfigureAwait(false);

        while (true)
        {
            var repairer              = new GameRepairer(gamePath.FullName, TimeSpan.FromMilliseconds(100));
            var repairerBox           = new StrongBox<GameRepairer?>(repairer);
            var cancellationRequested = false;

            using var pollCancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            session.SetCancelHandler
            (() =>
                {
                    if (cancellationRequested)
                        return;

                    var currentRepairer = repairerBox.Value;
                    if (currentRepairer == null)
                        return;

                    cancellationRequested = true;
                    session.ApplySnapshot(GameClientFileTaskSupport.CreateDisabledCancelSnapshot(GameClientFileTaskSupport.CreateRepairerSnapshot(currentRepairer)));
                    currentRepairer.Cancel();
                }
            );

            var pollingTask = GameClientFileTaskSupport.PollSnapshotAsync
            (
                session,
                () => GameClientFileTaskSupport.CreateRepairerSnapshot(repairer),
                pollCancellationTokenSource.Token
            );
            var runTask = repairer.RunAsync(pollCancellationTokenSource.Token);

            try
            {
                await runTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // ignored
            }

            pollCancellationTokenSource.Cancel();
            await GameClientFileTaskSupport.AwaitPollingTaskAsync(pollingTask).ConfigureAwait(false);

            switch (repairer.State)
            {
                case GameRepairer.RepairState.Done:
                {
                    var action = await session.WaitForChoiceAsync(GameClientFileTaskSupport.CreateRepairCompletedSnapshot(repairer)).ConfigureAwait(false);

                    if (action == GameClientFileTaskWindowAction.Primary)
                    {
                        return new GameClientFileTaskResult
                        {
                            Status           = GameClientFileTaskResultStatus.Success,
                            ShouldLaunchGame = true
                        };
                    }

                    return new GameClientFileTaskResult
                    {
                        Status = GameClientFileTaskResultStatus.Success
                    };
                }

                case GameRepairer.RepairState.Error:
                {
                    var action = await session.WaitForChoiceAsync
                                              (
                                                  GameClientFileTaskSupport.CreateChoiceSnapshot(TITLE, "修复未完成", "修复失败: 可能需要重新安装游戏", "重试", "关闭")
                                              )
                                              .ConfigureAwait(false);

                    if (action == GameClientFileTaskWindowAction.Primary)
                        continue;

                    return new GameClientFileTaskResult
                    {
                        Status = GameClientFileTaskResultStatus.Failed
                    };
                }

                case GameRepairer.RepairState.Cancelled:
                    if (cancellationToken.IsCancellationRequested)
                    {
                        return new GameClientFileTaskResult
                        {
                            Status = GameClientFileTaskResultStatus.Cancelled
                        };
                    }

                    return await GameClientFileTaskSupport.WaitForCloseAsync
                                                          (
                                                              session,
                                                              GameClientFileTaskSupport.CreateCancelledSnapshot(TITLE, "已取消修复"),
                                                              GameClientFileTaskResultStatus.Cancelled
                                                          )
                                                          .ConfigureAwait(false);

                default:
                    return await GameClientFileTaskSupport.WaitForCloseAsync
                                                          (
                                                              session,
                                                              GameClientFileTaskSupport.CreateFailureSnapshot(TITLE, "修复失败", "任务未能正常完成"),
                                                              GameClientFileTaskResultStatus.Failed
                                                          )
                                                          .ConfigureAwait(false);
            }
        }
    }
}
