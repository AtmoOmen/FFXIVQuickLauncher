using Microsoft.Extensions.DependencyInjection;
using XIVLauncher.Application.Update;
using XIVLauncher.Windows.Dialogs;
using XIVLauncher.Windows.Services;
using WpfApplication = System.Windows.Application;

namespace XIVLauncher.Windows.Presenters;

internal sealed class WPFUpdatePresenter
(
    IUIDispatcher    dispatcher,
    IServiceProvider services,
    IDialogService   dialogService
) : IUpdatePresenter
{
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
        dialogService.ShowErrorAsync
        (
            $"错误：{detailMessage}{Environment.NewLine}{Environment.NewLine}{hintMessage}",
            toolActions: DialogToolActions.OfficialLauncher | DialogToolActions.CopyDetails
        );

    public Task<bool> ConfirmSkipUpdateAsync() =>
        dialogService.ConfirmAsync
        (
            "无法完成更新检查。根据你的设置，是否继续使用当前版本？\n请注意：这通常意味着当前无法稳定连接更新源，即使进入 XIVLauncher，也可能无法完成 Dalamud 的更新检查与下载。",
            confirmText: "继续使用",
            cancelText: "退出",
            tone: DialogTone.Question
        );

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
