using System.Runtime.CompilerServices;
using Serilog;
using XIVLauncher.Core;
using XIVLauncher.GamePatch.Integrity;
using XIVLauncher.GamePatch.Integrity.Models;

namespace XIVLauncher.Application.GameClientFiles;

public sealed class GameIntegrityCheckHandler
{
    private readonly AppPaths          appPaths;
    private readonly GameRepairHandler repairHandler;

    public GameIntegrityCheckHandler
    (
        AppPaths          appPaths,
        GameRepairHandler repairHandler
    )
    {
        this.appPaths      = appPaths;
        this.repairHandler = repairHandler;
    }

    public async Task<GameClientFileTaskResult> RunAsync
    (
        IGameFileTaskSession session,
        DirectoryInfo?       selectedGamePath,
        CancellationToken    cancellationToken = default
    )
    {
        const string TITLE = "检查游戏完整性";

        if (!GameClientFileTaskSupport.TryGetValidGamePath(selectedGamePath, out var gamePath, out var gamePathError))
            return await GameClientFileTaskSupport.WaitForCloseAsync
                                                  (
                                                      session,
                                                      GameClientFileTaskSupport.CreateFailureSnapshot(TITLE, gamePathError),
                                                      GameClientFileTaskResultStatus.Failed
                                                  )
                                                  .ConfigureAwait(false);

        using var cancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var       ctsBox                  = new StrongBox<CancellationTokenSource?>(cancellationTokenSource);
        session.SetCancelHandler(() => ctsBox.Value?.Cancel());
        session.ApplySnapshot(GameClientFileTaskSupport.CreateRunningSnapshot(TITLE, "正在获取完整性参考数据", true));

        IntegrityCheckCompareOutcome outcome;

        try
        {
            var progress = new Progress<IntegrityCheckProgress>
                (value => session.ApplySnapshot(GameClientFileTaskSupport.CreateIntegrityCheckRunningSnapshot(TITLE, value)));
            outcome = await GameIntegrityChecker.CompareIntegrityAsync(progress, gamePath, false, cancellationTokenSource.Token).ConfigureAwait(false);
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
                                                      GameClientFileTaskSupport.CreateCancelledSnapshot(TITLE, "已取消完整性检查"),
                                                      GameClientFileTaskResultStatus.Cancelled
                                                  )
                                                  .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[GameClientFileTask] 完整性检查失败");
            return await GameClientFileTaskSupport.WaitForCloseAsync
                                                  (
                                                      session,
                                                      GameClientFileTaskSupport.CreateFailureSnapshot(TITLE, "检查游戏完整性失败", ex.Message),
                                                      GameClientFileTaskResultStatus.Failed
                                                  )
                                                  .ConfigureAwait(false);
        }

        switch (outcome.CompareResult)
        {
            case IntegrityCheckCompareResult.VersionUnsupported:
            {
                var action = await session.WaitForChoiceAsync
                                          (
                                              GameClientFileTaskSupport.CreateChoiceSnapshot
                                              (
                                                  TITLE,
                                                  "当前游戏版本无法直接检查完整性",
                                                  "当前游戏数据版本过旧或无法识别\n请先使用“修复游戏文件”更新到最新版本, 或重新下载完整游戏",
                                                  "开始修复",
                                                  "关闭"
                                              )
                                          )
                                          .ConfigureAwait(false);

                if (action == GameClientFileTaskWindowAction.Primary)
                    return await repairHandler.RunAsync(session, selectedGamePath, cancellationToken).ConfigureAwait(false);

                return new GameClientFileTaskResult
                {
                    Status = GameClientFileTaskResultStatus.Failed
                };
            }

            case IntegrityCheckCompareResult.ReferenceNotFound:
                return await GameClientFileTaskSupport.WaitForCloseAsync
                                                      (
                                                          session,
                                                          GameClientFileTaskSupport.CreateFailureSnapshot(TITLE, "当前游戏版本没有可用的完整性参考", "请先更新游戏后再重试"),
                                                          GameClientFileTaskResultStatus.Failed
                                                      )
                                                      .ConfigureAwait(false);

            case IntegrityCheckCompareResult.ReferenceFetchFailure:
                return await GameClientFileTaskSupport.WaitForCloseAsync
                                                      (
                                                          session,
                                                          GameClientFileTaskSupport.CreateFailureSnapshot(TITLE, "下载完整性检查参考文件失败", "请检查网络连接后重试"),
                                                          GameClientFileTaskResultStatus.Failed
                                                      )
                                                      .ConfigureAwait(false);

            case IntegrityCheckCompareResult.Valid:
                return await GameClientFileTaskSupport.WaitForCloseAsync
                                                      (
                                                          session,
                                                          GameClientFileTaskSupport.CreateSuccessSnapshot(TITLE, "完整性检查已完成", "游戏安装完整"),
                                                          GameClientFileTaskResultStatus.Success
                                                      )
                                                      .ConfigureAwait(false);

            case IntegrityCheckCompareResult.Invalid:
            {
                var reportPath = Path.Combine(appPaths.RoamingPath, "integrityreport.txt");
                Directory.CreateDirectory(appPaths.RoamingPath);
                await File.WriteAllTextAsync(reportPath, outcome.Report, cancellationTokenSource.Token).ConfigureAwait(false);

                var action = await session.WaitForChoiceAsync
                                          (
                                              GameClientFileTaskSupport.CreateChoiceSnapshot
                                              (
                                                  TITLE,
                                                  "检测到部分游戏文件可能已被修改或损坏",
                                                  $"完整性报告已保存到\n{reportPath}",
                                                  "开始修复",
                                                  "关闭"
                                              )
                                          )
                                          .ConfigureAwait(false);

                if (action == GameClientFileTaskWindowAction.Primary)
                    return await repairHandler.RunAsync(session, selectedGamePath, cancellationToken).ConfigureAwait(false);

                return new GameClientFileTaskResult
                {
                    Status = GameClientFileTaskResultStatus.IntegrityInvalid
                };
            }

            default:
                throw new InvalidOperationException($"未知完整性检查结果: {outcome.CompareResult}");
        }
    }
}
