using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using XIVLauncher.Application.Update;
using XIVLauncher.Windows.Services;
using WpfApplication = System.Windows.Application;

namespace XIVLauncher.Windows.Presenters;

internal sealed class WPFUpdatePresenter
(
    IUIDispatcher    dispatcher,
    IServiceProvider services
) : IUpdatePresenter
{
    private const string LAUNCHER_TITLE = "XIVLauncherCN (Soil)";

    private LoadingDialog? loadingDialog;

    public void SetStatus
    (
        string message
    ) =>
        dispatcher.Invoke
        (() =>
            {
                if (loadingDialog is not { IsClosed: false })
                {
                    loadingDialog = new LoadingDialog();
                    loadingDialog.Show();
                }

                loadingDialog.SetMessage(message);
            }
        );

    public void ReportProgress
    (
        int percentage
    ) =>
        dispatcher.Invoke(() => loadingDialog?.ReportProgress(percentage));

    public Task ShowChangelogAsync
    (
        string  version,
        string? markdown
    ) =>
        dispatcher.InvokeAsync
        (() =>
            {
                CloseDialogCore();

                var window = ActivatorUtilities.CreateInstance<ChangelogWindow>(services);
                window.UpdateVersion(version);

                if (!string.IsNullOrEmpty(markdown))
                    window.ChangeLogText.Markdown = markdown;

                if (WpfApplication.Current?.MainWindow is { IsVisible: true } owner)
                {
                    window.Owner         = owner;
                    window.ShowInTaskbar = false;
                }

                window.ShowDialog();
            }
        );

    public Task ShowUpdateErrorAsync
    (
        string detailMessage,
        string hintMessage
    ) =>
        dispatcher.InvokeAsync
        (() =>
             CustomMessageBox.Show
             (
                 $"错误：{detailMessage}{Environment.NewLine}{Environment.NewLine}{hintMessage}",
                 LAUNCHER_TITLE,
                 MessageBoxButton.OK,
                 MessageBoxImage.Error,
                 showOfficialLauncher: true
             )
        );

    public Task<bool> ConfirmSkipUpdateAsync()
    {
        var completionSource = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        dispatcher.Invoke
        (() =>
            {
                try
                {
                    var result = CustomMessageBox.Show
                    (
                        "无法完成更新检查。根据你的设置，是否继续使用当前版本？\n请注意：这通常意味着当前无法稳定连接更新源，即使进入 XIVLauncher，也可能无法完成 Dalamud 的更新检查与下载。",
                        LAUNCHER_TITLE,
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Question,
                        showDiscordLink: false,
                        showHelpLinks: false
                    );

                    completionSource.TrySetResult(result == MessageBoxResult.Yes);
                }
                catch (Exception ex)
                {
                    completionSource.TrySetException(ex);
                }
            }
        );

        return completionSource.Task;
    }

    public void CloseDialog() =>
        dispatcher.Invoke(CloseDialogCore);

    private void CloseDialogCore()
    {
        if (loadingDialog == null)
            return;

        loadingDialog.Close();
        loadingDialog = null;
    }
}
