using Serilog;
using Velopack;
using Velopack.Sources;
using XIVLauncher.Core.Constants;
using XIVLauncher.Core.Http;
using XIVLauncher.Settings;

namespace XIVLauncher.Application.Update;

public sealed class LauncherUpdateService
(
    ISettingsStore   settingsStore,
    IUpdatePresenter presenter
)
{
    private const string UPDATE_FAIL_HINT = "请检查网络、代理链路与安全软件设置。若问题持续，请稍后重试，并将 XIVLauncherCN 加入安全软件白名单。";

    public async Task<LauncherUpdateOutcome> RunAsync
    (
        bool              restartedByUpdater,
        CancellationToken cancellationToken = default
    )
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            var updateOptions = new UpdateOptions
            {
                ExplicitChannel       = "win",
                AllowVersionDowngrade = false
            };

            var downloader = new XLHttpClientFileDownloader();
            var updateSource = new SimpleWebSource
            (
                Links.LAUNCHER_DISTRIBUTE_BASE_URL,
                downloader
            );

            var updateManager = new UpdateManager(updateSource, updateOptions);

            if (restartedByUpdater)
            {
                if (updateManager.UpdatePendingRestart is { } pendingUpdate)
                {
                    Log.Warning
                    (
                        "Velopack 已重启启动器，但更新尚未安装。当前版本 {CurrentVersion}，待安装版本 {TargetVersion}",
                        updateManager.CurrentVersion,
                        pendingUpdate.Version
                    );
                    await presenter.ShowUpdateErrorAsync
                    (
                        $"启动器仍在运行 {updateManager.CurrentVersion}，未能安装更新 {pendingUpdate.Version}。这通常是因为安装目录中的文件正被其他程序占用（常见为其他启动器实例、杀毒软件或反作弊软件），也可能是目录权限不足或安全软件拦截所致。",
                        "请关闭其他启动器实例及占用安装目录的程序（必要时重启电脑），并确保安装目录具备写入权限与安全软件白名单后，再重新手动启动以完成更新。"
                    ).ConfigureAwait(false);

                    if (settingsStore.Settings.Patch.EnableSkipUpdate && await presenter.ConfirmSkipUpdateAsync().ConfigureAwait(false))
                        return LauncherUpdateOutcome.Continue;

                    return LauncherUpdateOutcome.ExitRequested;
                }

                Log.Information("启动器已由更新器重启，跳过本轮在线更新检查");

                return LauncherUpdateOutcome.Continue;
            }

            Log.Information("开始检查启动器更新，发行源 {UpdateBaseUrl}", Links.LAUNCHER_DISTRIBUTE_BASE_URL);
            presenter.SetStatus("正在检查启动器更新...");

            var newRelease = await updateManager.CheckForUpdatesAsync().ConfigureAwait(false);

            if (newRelease == null)
                return LauncherUpdateOutcome.Continue;

            cancellationToken.ThrowIfCancellationRequested();

            var changelog = newRelease.TargetFullRelease.NotesMarkdown;
            presenter.SetStatus("正在下载启动器更新...");
            presenter.ReportProgress(0);

            await updateManager.DownloadUpdatesAsync
            (
                newRelease,
                progress =>
                {
                    presenter.SetStatus("正在下载启动器更新...");
                    presenter.ReportProgress(progress);
                },
                cancellationToken
            ).ConfigureAwait(false);

            presenter.SetStatus("正在安装启动器更新...");
            presenter.ReportProgress(100);

            try
            {
                var version = newRelease.TargetFullRelease.Version.ToString();
                await presenter.ShowChangelogAsync(version, changelog).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "无法显示更新日志窗口，直接进入更新安装流程。");
            }

            updateManager.ApplyUpdatesAndRestart(newRelease);

            return LauncherUpdateOutcome.Restarting;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "启动器更新失败");

            var detailMessage = GetUpdateFailureMessage(ex);
            await presenter.ShowUpdateErrorAsync(detailMessage, UPDATE_FAIL_HINT).ConfigureAwait(false);

            if (settingsStore.Settings.Patch.EnableSkipUpdate && await presenter.ConfirmSkipUpdateAsync().ConfigureAwait(false))
                return LauncherUpdateOutcome.Continue;

            return LauncherUpdateOutcome.ExitRequested;
        }
    }

    internal static string GetUpdateFailureMessage
    (
        Exception exception
    ) =>
        exception switch
        {
            TimeoutException timeoutException => timeoutException.Message,
            _ when exception.FindHTTPRequestException() is { StatusCode: not null } httpRequestException => (int)httpRequestException.StatusCode switch
            {
                403 or 444 or 522 => $"更新源返回错误状态码 {(int)httpRequestException.StatusCode}{Environment.NewLine}{httpRequestException.Message}",
                _                 => $"更新请求失败, 状态码 {(int)httpRequestException.StatusCode}{Environment.NewLine}{httpRequestException.Message}"
            },
            OperationCanceledException => "更新请求已被取消。",
            _                          => exception.Message
        };
}
