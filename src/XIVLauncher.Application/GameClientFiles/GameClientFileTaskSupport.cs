using System.Diagnostics.CodeAnalysis;
using XIVLauncher.Core;
using XIVLauncher.Core.Utilities;
using XIVLauncher.GamePatch;
using XIVLauncher.GamePatch.Install;
using XIVLauncher.GamePatch.Integrity.Models;
using XIVLauncher.GamePatch.Repair;
using XIVLauncher.GamePatch.Update.Models;
using XIVLauncher.Settings;

namespace XIVLauncher.Application.GameClientFiles;

internal static class GameClientFileTaskSupport
{
    public static bool TryResolvePatchPath
    (
        AppPaths                               appPaths,
        ISettingsStore                         settingsStore,
        [NotNullWhen(true)] out DirectoryInfo? patchPath,
        out                     string         errorMessage
    )
    {
        try
        {
            var currentPatchPath  = settingsStore.Settings.Game.PatchPath;
            var resolvedPatchPath = AppPaths.ResolvePatchPath(currentPatchPath, appPaths.RoamingPath);

            if (!ReferenceEquals(currentPatchPath, resolvedPatchPath))
                settingsStore.Update(settings => settings.Game.PatchPath = resolvedPatchPath);

            patchPath    = resolvedPatchPath;
            errorMessage = string.Empty;
            return true;
        }
        catch (Exception ex)
        {
            patchPath    = null;
            errorMessage = $"解析更新文件路径失败\n{ex.Message}";
            return false;
        }
    }

    public static bool TryGetValidGamePath
    (
        DirectoryInfo?                         selectedGamePath,
        [NotNullWhen(true)] out DirectoryInfo? gamePath,
        out                     string         errorMessage
    )
    {
        if (selectedGamePath is not { Exists: true })
        {
            gamePath     = null;
            errorMessage = "请先选择游戏目录";
            return false;
        }

        gamePath     = selectedGamePath;
        errorMessage = string.Empty;
        return true;
    }

    public static bool TryGetGamePath
    (
        DirectoryInfo?                         selectedGamePath,
        [NotNullWhen(true)] out DirectoryInfo? gamePath,
        out                     string         errorMessage
    )
    {
        if (selectedGamePath == null || string.IsNullOrWhiteSpace(selectedGamePath.FullName))
        {
            gamePath     = null;
            errorMessage = "请先选择游戏目录";
            return false;
        }

        gamePath     = selectedGamePath;
        errorMessage = string.Empty;
        return true;
    }

    public static async Task<GameClientFileTaskResult> WaitForCloseAsync
    (
        IGameFileTaskSession           session,
        GameClientFileTaskSnapshot     snapshot,
        GameClientFileTaskResultStatus status
    )
    {
        await session.WaitForCloseAsync(snapshot).ConfigureAwait(false);

        return new GameClientFileTaskResult
        {
            Status = status
        };
    }

    public static async Task AwaitPollingTaskAsync
    (
        Task pollingTask
    )
    {
        try
        {
            await pollingTask.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // ignored
        }
    }

    public static async Task PollSnapshotAsync
    (
        IGameFileTaskSession             session,
        Func<GameClientFileTaskSnapshot> snapshotFactory,
        CancellationToken                cancellationToken
    )
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            session.ApplySnapshot(snapshotFactory());
            await Task.Delay(100, cancellationToken).ConfigureAwait(false);
        }
    }

    public static GameClientFileTaskSnapshot CreateRepairerSnapshot
    (
        GameRepairer repairer
    ) =>
        repairer.State switch
        {
            GameRepairer.RepairState.DownloadMeta => new GameClientFileTaskSnapshot
            {
                Title      = "修复游戏文件",
                PhaseText  = "正在获取修复清单",
                DetailText = repairer.CurrentFile,
                Progress = repairer.Total == 0 ?
                               0 :
                               100.0 * repairer.Progress / repairer.Total,
                IsProgressIndeterminate = false,
                StatusText              = $"{APIHelper.BytesToString(repairer.Progress)}/{APIHelper.BytesToString(repairer.Total)}",
                SpeedText               = $"{APIHelper.BytesToString(repairer.Speed)}/s",
                EtaText                 = FormatEstimatedTime(repairer.Total - repairer.Progress, repairer.Speed),
                PrimaryButtonText       = "取消",
                IsPrimaryButtonVisible  = true,
                IsPrimaryButtonEnabled  = true,
                IsRunning               = true
            },
            GameRepairer.RepairState.Repairing => new GameClientFileTaskSnapshot
            {
                Title = "修复游戏文件",
                PhaseText = repairer.CurrentMetaInstallState == GameFileDownloader.InstallTaskState.NotStarted ?
                                "正在验证游戏文件" :
                                "正在修复游戏文件",
                DetailText = repairer.CurrentFile,
                Progress = repairer.Total == 0 ?
                               0 :
                               100.0 * repairer.Progress / repairer.Total,
                IsProgressIndeterminate = false,
                StatusText =
                    $"{Math.Min(repairer.TaskIndex + 1, repairer.TaskCount)}/{repairer.TaskCount} - {APIHelper.BytesToString(repairer.Progress)}/{APIHelper.BytesToString(repairer.Total)}",
                SpeedText = GetDownloaderSpeedText(repairer.CurrentMetaInstallState, repairer.Speed),
                EtaText   = GetDownloaderEtaText(repairer.CurrentMetaInstallState, repairer.Total - repairer.Progress, repairer.Speed),
                Items = repairer.IsDownloading ?
                            GetRepairerItems(repairer) :
                            [],
                PrimaryButtonText = repairer.CurrentMetaInstallState == GameFileDownloader.InstallTaskState.NotStarted ?
                                        string.Empty :
                                        "取消",
                IsPrimaryButtonVisible = repairer.CurrentMetaInstallState != GameFileDownloader.InstallTaskState.NotStarted,
                IsPrimaryButtonEnabled = repairer.CurrentMetaInstallState != GameFileDownloader.InstallTaskState.NotStarted,
                IsRunning              = true
            },
            _ => new GameClientFileTaskSnapshot
            {
                Title     = "修复游戏文件",
                PhaseText = "正在准备修复任务",
                Progress = repairer.State == GameRepairer.RepairState.Done ?
                               100 :
                               0,
                IsProgressIndeterminate = repairer.State != GameRepairer.RepairState.Done,
                IsRunning               = true
            }
        };

    public static GameClientFileTaskSnapshot CreateInstallerSnapshot
    (
        GameInstaller installer
    ) =>
        installer.State switch
        {
            GameInstaller.InstallState.DownloadMeta => new GameClientFileTaskSnapshot
            {
                Title      = "安装游戏文件",
                PhaseText  = "正在获取游戏文件清单",
                DetailText = installer.CurrentFile,
                Progress = installer.Total == 0 ?
                               0 :
                               100.0 * installer.Progress / installer.Total,
                IsProgressIndeterminate = false,
                StatusText              = $"{APIHelper.BytesToString(installer.Progress)}/{APIHelper.BytesToString(installer.Total)}",
                SpeedText               = $"{APIHelper.BytesToString(installer.Speed)}/s",
                EtaText                 = FormatEstimatedTime(installer.Total - installer.Progress, installer.Speed),
                PrimaryButtonText       = "取消",
                IsPrimaryButtonVisible  = true,
                IsPrimaryButtonEnabled  = true,
                IsRunning               = true
            },
            GameInstaller.InstallState.Installing => new GameClientFileTaskSnapshot
            {
                Title = "安装游戏文件",
                PhaseText = installer.CurrentMetaInstallState == GameFileDownloader.InstallTaskState.NotStarted ?
                                "正在验证游戏文件" :
                                "正在下载游戏文件",
                DetailText = installer.CurrentFile,
                Progress = installer.Total == 0 ?
                               0 :
                               100.0 * installer.Progress / installer.Total,
                IsProgressIndeterminate = false,
                StatusText =
                    $"{Math.Min(installer.TaskIndex + 1, installer.TaskCount)}/{installer.TaskCount} - {APIHelper.BytesToString(installer.Progress)}/{APIHelper.BytesToString(installer.Total)}",
                SpeedText = GetDownloaderSpeedText(installer.CurrentMetaInstallState, installer.Speed),
                EtaText   = GetDownloaderEtaText(installer.CurrentMetaInstallState, installer.Total - installer.Progress, installer.Speed),
                PrimaryButtonText = installer.CurrentMetaInstallState == GameFileDownloader.InstallTaskState.NotStarted ?
                                        string.Empty :
                                        "取消",
                IsPrimaryButtonVisible = installer.CurrentMetaInstallState != GameFileDownloader.InstallTaskState.NotStarted,
                IsPrimaryButtonEnabled = installer.CurrentMetaInstallState != GameFileDownloader.InstallTaskState.NotStarted,
                IsRunning              = true
            },
            _ => new GameClientFileTaskSnapshot
            {
                Title     = "安装游戏文件",
                PhaseText = "正在准备安装任务",
                Progress = installer.State == GameInstaller.InstallState.Done ?
                               100 :
                               0,
                IsProgressIndeterminate = installer.State != GameInstaller.InstallState.Done,
                IsRunning               = true
            }
        };

    public static GameClientFileTaskSnapshot CreateGamePatchSnapshot
    (
        GamePatchProgress progress
    )
    {
        var statusText = progress.StatusText;

        if (string.IsNullOrWhiteSpace(statusText) && progress is { IsByteProgress: true, Total: > 0 })
            statusText = $"{APIHelper.BytesToString(progress.Progress)}/{APIHelper.BytesToString(progress.Total)}";

        return new GameClientFileTaskSnapshot
        {
            Title = "更新游戏文件",
            PhaseText = string.IsNullOrWhiteSpace(progress.PhaseText) ?
                            "正在准备更新任务" :
                            progress.PhaseText,
            DetailText = progress.CurrentFile,
            Progress = progress.Total == 0 ?
                           0 :
                           100.0 * progress.Progress / progress.Total,
            IsProgressIndeterminate = progress.Total == 0,
            StatusText              = statusText,
            SpeedText = progress.Speed > 0 ?
                            $"{APIHelper.BytesToString(progress.Speed)}/s" :
                            string.Empty,
            EtaText = progress.IsByteProgress ?
                          FormatEstimatedTime((long)(progress.Total - progress.Progress), progress.Speed) :
                          string.Empty,
            IsRunning = true
        };
    }

    public static GameClientFileTaskSnapshot CreateInstallCompletedSnapshot
    (
        GameInstaller installer
    ) =>
        new()
        {
            Title                  = "安装游戏文件",
            PhaseText              = "安装已完成",
            DetailText             = $"游戏文件安装完成, 共下载 {installer.TaskCount} 个文件",
            PrimaryButtonText      = "启动游戏",
            IsPrimaryButtonVisible = true,
            IsPrimaryButtonEnabled = true,
            CloseButtonText        = "关闭",
            IsCloseButtonVisible   = true,
            IsCloseButtonEnabled   = true
        };

    public static GameClientFileTaskSnapshot CreateRepairCompletedSnapshot
    (
        GameRepairer repairer
    )
    {
        var detailText = repairer.NumBrokenFiles switch
        {
            0 => "未检测到任何损坏的游戏文件",
            _ => $"已成功修复 {repairer.NumBrokenFiles} 个游戏文件"
        };

        if (repairer.MovedFiles.Count != 0)
            detailText = $"{detailText}\n已将 {repairer.MovedFiles.Count} 个非原始游戏文件移动至\n{repairer.MovedFileToDir}";

        return new GameClientFileTaskSnapshot
        {
            Title                  = "修复游戏文件",
            PhaseText              = "修复已完成",
            DetailText             = detailText,
            PrimaryButtonText      = "启动游戏",
            IsPrimaryButtonVisible = true,
            IsPrimaryButtonEnabled = true,
            CloseButtonText        = "关闭",
            IsCloseButtonVisible   = true,
            IsCloseButtonEnabled   = true
        };
    }

    public static GameClientFileTaskSnapshot CreateIntegrityCheckRunningSnapshot
    (
        string                 title,
        IntegrityCheckProgress progress
    )
    {
        var phaseText = string.IsNullOrWhiteSpace(progress.PhaseText) ?
                            "正在检查游戏文件完整性" :
                            progress.PhaseText;
        var percent = progress.TotalFileCount == 0 ?
                          0 :
                          100.0 * progress.ProcessedFileCount / progress.TotalFileCount;

        return new GameClientFileTaskSnapshot
        {
            Title                   = title,
            PhaseText               = phaseText,
            DetailText              = progress.CurrentFile,
            Progress                = percent,
            IsProgressIndeterminate = progress.TotalFileCount == 0,
            StatusText = progress.TotalFileCount == 0 ?
                             string.Empty :
                             $"{progress.ProcessedFileCount}/{progress.TotalFileCount}",
            PrimaryButtonText      = "取消",
            IsPrimaryButtonVisible = true,
            IsPrimaryButtonEnabled = true,
            IsRunning              = true
        };
    }

    public static GameClientFileTaskSnapshot CreateDisabledCancelSnapshot
    (
        GameClientFileTaskSnapshot snapshot
    ) =>
        new()
        {
            Title                    = snapshot.Title,
            PhaseText                = snapshot.PhaseText,
            DetailText               = snapshot.DetailText,
            Progress                 = snapshot.Progress,
            IsProgressIndeterminate  = snapshot.IsProgressIndeterminate,
            StatusText               = snapshot.StatusText,
            SpeedText                = snapshot.SpeedText,
            EtaText                  = snapshot.EtaText,
            Items                    = snapshot.Items,
            PrimaryButtonText        = snapshot.PrimaryButtonText,
            IsPrimaryButtonVisible   = snapshot.IsPrimaryButtonVisible,
            IsPrimaryButtonEnabled   = false,
            SecondaryButtonText      = snapshot.SecondaryButtonText,
            IsSecondaryButtonVisible = snapshot.IsSecondaryButtonVisible,
            IsSecondaryButtonEnabled = snapshot.IsSecondaryButtonEnabled,
            CloseButtonText          = snapshot.CloseButtonText,
            IsCloseButtonVisible     = snapshot.IsCloseButtonVisible,
            IsCloseButtonEnabled     = snapshot.IsCloseButtonEnabled,
            IsRunning                = snapshot.IsRunning
        };

    public static GameClientFileTaskSnapshot CreateRunningSnapshot
    (
        string title,
        string phaseText,
        bool   showPrimaryButton = false
    ) =>
        new()
        {
            Title                   = title,
            PhaseText               = phaseText,
            IsProgressIndeterminate = true,
            PrimaryButtonText = showPrimaryButton ?
                                    "取消" :
                                    string.Empty,
            IsPrimaryButtonVisible = showPrimaryButton,
            IsPrimaryButtonEnabled = showPrimaryButton,
            IsRunning              = true
        };

    public static GameClientFileTaskSnapshot CreateRuntimeDownloadSnapshot
    (
        string title,
        long?  total,
        long   downloaded
    ) =>
        new()
        {
            Title     = title,
            PhaseText = "正在下载补丁安装器运行时",
            Progress = total > 0 ?
                           100.0 * downloaded / total.Value :
                           0,
            IsProgressIndeterminate = total <= 0,
            StatusText = total > 0 ?
                             $"{APIHelper.BytesToString(downloaded)}/{APIHelper.BytesToString(total.Value)}" :
                             APIHelper.BytesToString(downloaded),
            PrimaryButtonText      = "取消",
            IsPrimaryButtonVisible = true,
            IsPrimaryButtonEnabled = true,
            IsRunning              = true
        };

    public static GameClientFileTaskSnapshot CreateSuccessSnapshot
    (
        string title,
        string phaseText,
        string detailText
    ) =>
        new()
        {
            Title                = title,
            PhaseText            = phaseText,
            DetailText           = detailText,
            Progress             = 100,
            CloseButtonText      = "关闭",
            IsCloseButtonVisible = true,
            IsCloseButtonEnabled = true
        };

    public static GameClientFileTaskSnapshot CreateFailureSnapshot
    (
        string title,
        string phaseText,
        string detailText = ""
    ) =>
        new()
        {
            Title                = title,
            PhaseText            = phaseText,
            DetailText           = detailText,
            CloseButtonText      = "关闭",
            IsCloseButtonVisible = true,
            IsCloseButtonEnabled = true
        };

    public static GameClientFileTaskSnapshot CreateCancelledSnapshot
    (
        string title,
        string phaseText
    ) =>
        new()
        {
            Title                = title,
            PhaseText            = phaseText,
            CloseButtonText      = "关闭",
            IsCloseButtonVisible = true,
            IsCloseButtonEnabled = true
        };

    public static GameClientFileTaskSnapshot CreateChoiceSnapshot
    (
        string title,
        string phaseText,
        string detailText,
        string primaryButtonText,
        string closeButtonText
    ) =>
        new()
        {
            Title                  = title,
            PhaseText              = phaseText,
            DetailText             = detailText,
            PrimaryButtonText      = primaryButtonText,
            IsPrimaryButtonVisible = true,
            IsPrimaryButtonEnabled = true,
            CloseButtonText        = closeButtonText,
            IsCloseButtonVisible   = true,
            IsCloseButtonEnabled   = true
        };

    private static IReadOnlyList<GameClientFileTaskItemSnapshot> GetRepairerItems
    (
        GameRepairer repairer
    ) =>
    [
        .. repairer.GetCurrentInstallProgressEntries()
                   .OrderBy(entry => entry.Key)
                   .Take(8)
                   .Select
                   (entry => new GameClientFileTaskItemSnapshot
                       {
                           Title = entry.Value.FilePath,
                           Progress = entry.Value.Total == 0 ?
                                          0 :
                                          100.0 * entry.Value.Progress / entry.Value.Total,
                           IsIndeterminate = false
                       }
                   )
    ];

    private static string GetDownloaderSpeedText
    (
        GameFileDownloader.InstallTaskState state,
        long                                speed
    ) =>
        state switch
        {
            GameFileDownloader.InstallTaskState.Connecting => "正在连接",
            _                                              => $"{APIHelper.BytesToString(speed)}/s"
        };

    private static string GetDownloaderEtaText
    (
        GameFileDownloader.InstallTaskState state,
        long                                remaining,
        long                                speed
    ) =>
        state switch
        {
            GameFileDownloader.InstallTaskState.Connecting => string.Empty,
            _                                              => FormatEstimatedTime(remaining, speed)
        };

    private static string FormatEstimatedTime
    (
        long remaining,
        long speed
    )
    {
        if (speed <= 0)
            return string.Empty;

        var remainingSeconds = (int)Math.Ceiling((double)remaining / speed);
        remainingSeconds = Math.Clamp(remainingSeconds, 0, (60 * 60 * 100) - 1);

        return remainingSeconds < 60 * 60 ?
                   $"{remainingSeconds / 60:00}:{remainingSeconds % 60:00}" :
                   $"{remainingSeconds / 60                       / 60:00}:{remainingSeconds / 60 % 60:00}:{remainingSeconds % 60:00}";
    }
}
