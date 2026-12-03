using System.Runtime.CompilerServices;
using Serilog;
using XIVLauncher.Core;
using XIVLauncher.Game.Runtime;
using XIVLauncher.GamePatch;
using XIVLauncher.GamePatch.Models;
using XIVLauncher.GamePatch.Repair;
using XIVLauncher.GamePatch.Update;
using XIVLauncher.GamePatch.Update.Models;
using XIVLauncher.Settings;

namespace XIVLauncher.Application.GameClientFiles;

public sealed class GameUpdateHandler
{
    private readonly AppPaths                appPaths;
    private readonly GameFreshInstallHandler freshInstallHandler;
    private readonly IGameFileTaskPresenter  presenter;
    private readonly GameRepairHandler       repairHandler;
    private readonly ISettingsStore          settingsStore;

    public GameUpdateHandler
    (
        AppPaths                appPaths,
        ISettingsStore          settingsStore,
        IGameFileTaskPresenter  presenter,
        GameFreshInstallHandler freshInstallHandler,
        GameRepairHandler       repairHandler
    )
    {
        this.appPaths            = appPaths;
        this.settingsStore       = settingsStore;
        this.presenter           = presenter;
        this.freshInstallHandler = freshInstallHandler;
        this.repairHandler       = repairHandler;
    }

    public async Task<GameClientFileTaskResult> RunAsync
    (
        IGameFileTaskSession session,
        DirectoryInfo?       selectedGamePath,
        CancellationToken    cancellationToken = default
    )
    {
        const string TITLE = "更新游戏文件";

        Log.Information("[GameClientFileTask] 开始更新流程");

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

            Log.Warning("[GameClientFileTask] 游戏路径无效: {Message}", gamePathError);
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
            Log.Warning("[GameClientFileTask] 当前游戏路径未检测到安装");
            var action = await session.WaitForChoiceAsync
                                      (
                                          GameClientFileTaskSupport.CreateChoiceSnapshot(TITLE, "所选路径中没有检测到游戏安装", "是否下载安装完整游戏?", "开始安装", "关闭")
                                      )
                                      .ConfigureAwait(false);

            if (action == GameClientFileTaskWindowAction.Primary)
                return await freshInstallHandler.RunAsync(session, selectedGamePath, cancellationToken).ConfigureAwait(false);

            return new GameClientFileTaskResult
            {
                Status = GameClientFileTaskResultStatus.Failed
            };
        }

        if (!GameClientFileTaskSupport.TryResolvePatchPath(appPaths, settingsStore, out var patchPath, out var patchPathError))
        {
            Log.Warning("[GameClientFileTask] 更新文件路径无效: {Message}", patchPathError);
            return await GameClientFileTaskSupport.WaitForCloseAsync
                                                  (
                                                      session,
                                                      GameClientFileTaskSupport.CreateFailureSnapshot(TITLE, patchPathError),
                                                      GameClientFileTaskResultStatus.Failed
                                                  )
                                                  .ConfigureAwait(false);
        }

        Log.Information("[GameClientFileTask] 更新检查路径, 游戏 {GamePath}, 补丁 {PatchPath}", gamePath.FullName, patchPath.FullName);

        using var cancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var       ctsBox                  = new StrongBox<CancellationTokenSource?>(cancellationTokenSource);
        session.SetCancelHandler(() => ctsBox.Value?.Cancel());
        session.ApplySnapshot(GameClientFileTaskSupport.CreateRunningSnapshot(TITLE, "正在检查游戏更新"));

        GameUpdateCheckResult checkResult;

        try
        {
            Log.Information("[GameClientFileTask] 正在检查游戏更新");
            checkResult = await GameUpdater.Check(gamePath, false, cancellationTokenSource.Token).ConfigureAwait(false);
            Log.Information("[GameClientFileTask] 更新检查完成, 需要更新 {NeedsUpdate}", checkResult.NeedsUpdate);
        }
        catch (UnsupportedGameVersionException ex)
        {
            Log.Warning(ex, "[GameClientFileTask] 当前游戏版本不受更新功能支持");
            var action = await session.WaitForChoiceAsync
                                      (
                                          GameClientFileTaskSupport.CreateChoiceSnapshot(TITLE, "当前游戏版本无法直接增量更新", ex.Message, "开始修复", "关闭")
                                      )
                                      .ConfigureAwait(false);

            if (action == GameClientFileTaskWindowAction.Primary)
                return await repairHandler.RunAsync(session, selectedGamePath, cancellationToken).ConfigureAwait(false);

            return new GameClientFileTaskResult
            {
                Status = GameClientFileTaskResultStatus.Failed
            };
        }
        catch (OperationCanceledException)
        {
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
                                                      GameClientFileTaskSupport.CreateCancelledSnapshot(TITLE, "已取消更新检查"),
                                                      GameClientFileTaskResultStatus.Cancelled
                                                  )
                                                  .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[GameClientFileTask] 更新检查失败");
            return await GameClientFileTaskSupport.WaitForCloseAsync
                                                  (
                                                      session,
                                                      GameClientFileTaskSupport.CreateFailureSnapshot(TITLE, "检查游戏更新失败", ex.Message),
                                                      GameClientFileTaskResultStatus.Failed
                                                  )
                                                  .ConfigureAwait(false);
        }

        if (!checkResult.NeedsUpdate)
            return await GameClientFileTaskSupport.WaitForCloseAsync
                                                  (
                                                      session,
                                                      GameClientFileTaskSupport.CreateSuccessSnapshot(TITLE, "更新检查已完成", "当前没有待安装的更新内容"),
                                                      GameClientFileTaskResultStatus.Success
                                                  )
                                                  .ConfigureAwait(false);

        if (checkResult.UpdatePlan == null)
            return await GameClientFileTaskSupport.WaitForCloseAsync
                                                  (
                                                      session,
                                                      GameClientFileTaskSupport.CreateFailureSnapshot(TITLE, "获取游戏更新计划失败"),
                                                      GameClientFileTaskResultStatus.Failed
                                                  )
                                                  .ConfigureAwait(false);

        return await RunGamePatchUpdateAsync(session, checkResult.UpdatePlan, gamePath, patchPath, cancellationToken).ConfigureAwait(false);
    }

    private async Task<GameClientFileTaskResult> RunGamePatchUpdateAsync
    (
        IGameFileTaskSession session,
        GameUpdatePlan       updatePlan,
        DirectoryInfo        gamePath,
        DirectoryInfo        patchPath,
        CancellationToken    cancellationToken
    )
    {
        const string TITLE = "更新游戏文件";

        using var mutex = new Mutex(false, "XivLauncherIsPatching");

        if (!mutex.WaitOne(0, false))
        {
            Log.Warning("[GameClientFileTask] 更新互斥锁已被占用");
            return await GameClientFileTaskSupport.WaitForCloseAsync
                                                  (
                                                      session,
                                                      GameClientFileTaskSupport.CreateFailureSnapshot(TITLE, "另一实例正在执行游戏更新", "请关闭其他 XIVLauncher 实例后重试"),
                                                      GameClientFileTaskResultStatus.Failed
                                                  )
                                                  .ConfigureAwait(false);
        }

        if (!await presenter.EnsureGameFilesNotInUseAsync(gamePath, _ => "关闭以下进程以更新游戏").ConfigureAwait(false))
        {
            Log.Warning("[GameClientFileTask] 检测到游戏文件被占用, 更新已取消");
            return await GameClientFileTaskSupport.WaitForCloseAsync
                                                  (
                                                      session,
                                                      GameClientFileTaskSupport.CreateCancelledSnapshot(TITLE, "已取消更新"),
                                                      GameClientFileTaskResultStatus.Cancelled
                                                  )
                                                  .ConfigureAwait(false);
        }

        using var cancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var       ctsBox                  = new StrongBox<CancellationTokenSource?>(cancellationTokenSource);
        session.SetCancelHandler(() => ctsBox.Value?.Cancel());

        var progress = new Progress<GamePatchProgress>(value => session.ApplySnapshot(GameClientFileTaskSupport.CreateGamePatchSnapshot(value)));

        try
        {
            var shimExecutablePath  = Path.Combine(appPaths.BaseDirectory, "VcdiffShim", "XIVLauncher.VcdiffShim.exe");
            var adminAccessRequired = GameRepairer.AdminAccessRequired(gamePath.FullName);
            var shimRuntimePath     = DotNetRuntimeManager.GetRuntimeDirectory(appPaths, "win-x64");

            if (adminAccessRequired)
            {
                session.ApplySnapshot(GameClientFileTaskSupport.CreateRunningSnapshot(TITLE, "正在准备运行时"));
                var runtimeVersion = await DotNetRuntimeManager.GetLatestVersionAsync(cancellationTokenSource.Token).ConfigureAwait(false);
                await DotNetRuntimeManager.EnsureRuntimeAsync
                                          (
                                              shimRuntimePath,
                                              runtimeVersion,
                                              "win-x64",
                                              "补丁安装器 .NET 运行时",
                                              message => session.ApplySnapshot(GameClientFileTaskSupport.CreateRunningSnapshot(TITLE, message)),
                                              (total, downloaded, _) =>
                                                  session.ApplySnapshot(GameClientFileTaskSupport.CreateRuntimeDownloadSnapshot(TITLE, total, downloaded)),
                                              cancellationTokenSource.Token
                                          )
                                          .ConfigureAwait(false);
            }

            Log.Information
            (
                "[GameClientFileTask] 准备安装更新, 当前 {CurrentGameVersion}/{CurrentDataVersion}, 目标 {TargetGameVersion}/{TargetDataVersion}, 包数量 {PackageCount}, 提权 {AdminAccessRequired}",
                updatePlan.CurrentGameVersion,
                updatePlan.CurrentDataVersion,
                updatePlan.TargetGameVersion,
                updatePlan.TargetDataVersion,
                updatePlan.Packages.Count,
                adminAccessRequired
            );

            using var vcdiffClient   = new VcdiffClient(shimExecutablePath, shimRuntimePath.FullName, adminAccessRequired);
            using var patchInstaller = new GamePatchInstaller();

            await patchInstaller.InstallAsync
                                (
                                    updatePlan,
                                    gamePath,
                                    patchPath,
                                    vcdiffClient,
                                    settingsStore.Settings.Patch.KeepPatches,
                                    TimeSpan.FromMilliseconds(100),
                                    progress,
                                    cancellationTokenSource.Token
                                )
                                .ConfigureAwait(false);

            Log.Information("[GameClientFileTask] 游戏更新安装完成");
            return await GameClientFileTaskSupport.WaitForCloseAsync
                                                  (
                                                      session,
                                                      GameClientFileTaskSupport.CreateSuccessSnapshot(TITLE, "游戏更新已完成", "所有更新内容已安装完成"),
                                                      GameClientFileTaskResultStatus.Success
                                                  )
                                                  .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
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
                                                      GameClientFileTaskSupport.CreateCancelledSnapshot(TITLE, "已取消更新"),
                                                      GameClientFileTaskResultStatus.Cancelled
                                                  )
                                                  .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[GameClientFileTask] 游戏更新失败");
            var action = await session.WaitForChoiceAsync
                                      (
                                          GameClientFileTaskSupport.CreateChoiceSnapshot(TITLE, "游戏更新失败", $"{ex.Message}\n可尝试修复游戏文件以恢复", "开始修复", "关闭")
                                      )
                                      .ConfigureAwait(false);

            if (action == GameClientFileTaskWindowAction.Primary)
                return await repairHandler.RunAsync(session, gamePath, cancellationToken).ConfigureAwait(false);

            return new GameClientFileTaskResult
            {
                Status = GameClientFileTaskResultStatus.Failed
            };
        }
    }
}
