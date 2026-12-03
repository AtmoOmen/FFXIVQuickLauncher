using System.Runtime.CompilerServices;
using XIVLauncher.Core;
using XIVLauncher.GamePatch.Install;
using XIVLauncher.Settings;

namespace XIVLauncher.Application.GameClientFiles;

public sealed class GameFreshInstallHandler
{
    private readonly AppPaths               appPaths;
    private readonly IGameFileTaskPresenter presenter;
    private readonly ISettingsStore         settingsStore;

    public GameFreshInstallHandler
    (
        AppPaths               appPaths,
        ISettingsStore         settingsStore,
        IGameFileTaskPresenter presenter
    )
    {
        this.appPaths      = appPaths;
        this.settingsStore = settingsStore;
        this.presenter     = presenter;
    }

    public async Task<GameClientFileTaskResult> RunAsync
    (
        IGameFileTaskSession session,
        DirectoryInfo?       selectedGamePath,
        CancellationToken    cancellationToken = default
    )
    {
        const string TITLE = "安装游戏文件";

        if (!GameClientFileTaskSupport.TryGetGamePath(selectedGamePath, out var gamePath, out var gamePathError))
            return await GameClientFileTaskSupport.WaitForCloseAsync
                                                  (
                                                      session,
                                                      GameClientFileTaskSupport.CreateFailureSnapshot(TITLE, gamePathError),
                                                      GameClientFileTaskResultStatus.Failed
                                                  )
                                                  .ConfigureAwait(false);

        if (!GameClientFileTaskSupport.TryResolvePatchPath(appPaths, settingsStore, out _, out var patchPathError))
            return await GameClientFileTaskSupport.WaitForCloseAsync
                                                  (
                                                      session,
                                                      GameClientFileTaskSupport.CreateFailureSnapshot(TITLE, patchPathError),
                                                      GameClientFileTaskResultStatus.Failed
                                                  )
                                                  .ConfigureAwait(false);

        if (!gamePath.Exists)
            gamePath.Create();

        gamePath.CreateSubdirectory("game");
        gamePath.CreateSubdirectory("boot");

        return await RunInstallerAsync(session, gamePath, cancellationToken).ConfigureAwait(false);
    }

    private async Task<GameClientFileTaskResult> RunInstallerAsync
    (
        IGameFileTaskSession session,
        DirectoryInfo        gamePath,
        CancellationToken    cancellationToken
    )
    {
        const string TITLE = "安装游戏文件";

        using var mutex = new Mutex(false, "XivLauncherIsPatching");

        if (!mutex.WaitOne(0, false))
            return await GameClientFileTaskSupport.WaitForCloseAsync
                                                  (
                                                      session,
                                                      GameClientFileTaskSupport.CreateFailureSnapshot(TITLE, "另一实例正在执行游戏更新", "请关闭其他 XIVLauncher 实例后重试"),
                                                      GameClientFileTaskResultStatus.Failed
                                                  )
                                                  .ConfigureAwait(false);

        if (!await presenter.EnsureGameFilesNotInUseAsync(gamePath, _ => "关闭以下进程以安装游戏").ConfigureAwait(false))
            return await GameClientFileTaskSupport.WaitForCloseAsync
                                                  (
                                                      session,
                                                      GameClientFileTaskSupport.CreateCancelledSnapshot(TITLE, "已取消安装"),
                                                      GameClientFileTaskResultStatus.Cancelled
                                                  )
                                                  .ConfigureAwait(false);

        while (true)
        {
            var installer             = new GameInstaller(gamePath.FullName, TimeSpan.FromMilliseconds(100));
            var installerBox          = new StrongBox<GameInstaller?>(installer);
            var cancellationRequested = false;

            using var pollCancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            session.SetCancelHandler
            (() =>
                {
                    if (cancellationRequested)
                        return;

                    var currentInstaller = installerBox.Value;
                    if (currentInstaller == null)
                        return;

                    cancellationRequested = true;
                    session.ApplySnapshot
                        (GameClientFileTaskSupport.CreateDisabledCancelSnapshot(GameClientFileTaskSupport.CreateInstallerSnapshot(currentInstaller)));
                    currentInstaller.Cancel();
                }
            );

            var pollingTask = GameClientFileTaskSupport.PollSnapshotAsync
            (
                session,
                () => GameClientFileTaskSupport.CreateInstallerSnapshot(installer),
                pollCancellationTokenSource.Token
            );
            var runTask = installer.RunAsync(pollCancellationTokenSource.Token);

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

            switch (installer.State)
            {
                case GameInstaller.InstallState.Done:
                {
                    var action = await session.WaitForChoiceAsync(GameClientFileTaskSupport.CreateInstallCompletedSnapshot(installer)).ConfigureAwait(false);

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

                case GameInstaller.InstallState.Error:
                {
                    var action = await session.WaitForChoiceAsync
                                              (
                                                  GameClientFileTaskSupport.CreateChoiceSnapshot(TITLE, "安装未完成", "安装失败: 可能需要检查网络连接", "重试", "关闭")
                                              )
                                              .ConfigureAwait(false);

                    if (action == GameClientFileTaskWindowAction.Primary)
                        continue;

                    return new GameClientFileTaskResult
                    {
                        Status = GameClientFileTaskResultStatus.Failed
                    };
                }

                case GameInstaller.InstallState.Cancelled:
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
                                                              GameClientFileTaskSupport.CreateCancelledSnapshot(TITLE, "已取消安装"),
                                                              GameClientFileTaskResultStatus.Cancelled
                                                          )
                                                          .ConfigureAwait(false);

                default:
                    return await GameClientFileTaskSupport.WaitForCloseAsync
                                                          (
                                                              session,
                                                              GameClientFileTaskSupport.CreateFailureSnapshot(TITLE, "安装失败", "任务未能正常完成"),
                                                              GameClientFileTaskResultStatus.Failed
                                                          )
                                                          .ConfigureAwait(false);
            }
        }
    }
}
