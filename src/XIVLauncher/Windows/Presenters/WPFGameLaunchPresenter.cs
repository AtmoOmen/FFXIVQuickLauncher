using System.Text;
using XIVLauncher.Application.Diagnostics;
using XIVLauncher.Application.GameLaunch;
using XIVLauncher.Windows.Dialogs;
using XIVLauncher.Windows.Services;
using XIVLauncher.Windows.ViewModel.Main;

namespace XIVLauncher.Windows.Presenters;

internal sealed class WPFGameLaunchPresenter
(
    IUIDispatcher       dispatcher,
    IDialogService      dialogService,
    IDiagnosticsService diagnosticsService
) : IGameLaunchPresenter
{
    public MainWindowViewModel? Host { get; set; }

    public Task ShowMessageAsync
    (
        string                title,
        string                message,
        GameLaunchMessageKind kind
    ) =>
        kind switch
        {
            GameLaunchMessageKind.Warning => dialogService.ShowWarningAsync(message, title),
            GameLaunchMessageKind.Error   => dialogService.ShowErrorAsync(message, title),
            _                             => dialogService.ShowInfoAsync(message, title)
        };

    public Task<bool> ConfirmGamePatchInstallAsync() =>
        dialogService.ConfirmAsync
        (
            "检测到新的游戏补丁。\n是否下载更新文件并安装？",
            confirmText: "是",
            cancelText: "否"
        );

    public Task<bool> ConfirmContinueWithoutDalamudAsync
    (
        string message
    ) =>
        dialogService.ConfirmAsync
        (
            $"{message}\n点击“确定”将继续以不启用 Dalamud 的方式启动游戏。",
            tone: DialogTone.Warning
        );

    public async Task<GameLaunchFailureChoice> ShowLaunchFailuresAsync
    (
        IReadOnlyList<GameLaunchFailure> failures
    )
    {
        var text = failures.Count == 1 ?
                       FormatFailure(failures[0]) :
                       "发生了多个错误。";
        var description = new StringBuilder();

        if (failures.Count > 1)
        {
            for (var index = 0; index < failures.Count; index++)
            {
                var failure = failures[index];
                text += $"\n{index + 1}. {failure.Summary}";

                if (!string.IsNullOrWhiteSpace(failure.Actionable))
                    text += $"\n    => {failure.Actionable}";

                if (!string.IsNullOrWhiteSpace(failure.Description))
                    description.Append($"########## 异常 {index + 1} ##########\n{failure.Description}\n\n");
            }
        }
        else if (!string.IsNullOrWhiteSpace(failures[0].Description))
        {
            description.Append(failures[0].Description);
        }

        if (failures.Any(failure => failure.Description != null))
        {
            if (description.Length > 0)
                description.Append("\n\n");

            description.Append(diagnosticsService.BuildEnvironmentSummary("Login"));
        }

        var buttons = new List<DialogButton<GameLaunchFailureChoice>>();

        if (failures.Any(failure => failure.CanTerminateProcessesAndRetry))
        {
            buttons.Add
            (
                new DialogButton<GameLaunchFailureChoice>
                (
                    GameLaunchFailureChoice.TerminateProcessesAndRetry,
                    "结束进程并重试",
                    DialogButtonRole.Destructive
                )
            );
        }

        buttons.Add(new DialogButton<GameLaunchFailureChoice>(GameLaunchFailureChoice.Retry, "重试", DialogButtonRole.Primary));
        buttons.Add(new DialogButton<GameLaunchFailureChoice>(GameLaunchFailureChoice.Close, "关闭", DialogButtonRole.Secondary, true, true));

        return await dialogService.ShowChoiceAsync
               (
                   text,
                   buttons,
                   GameLaunchFailureChoice.Close,
                   details: description.Length == 0 ?
                                null :
                                description.ToString(),
                   tone: DialogTone.Error,
                   toolActions: DialogToolActions.DiagnosticDefault
               ).ConfigureAwait(true);
    }

    public Task<GameExitChoice> ConfirmRestartAfterAbnormalExitAsync
    (
        uint exitCode
    ) =>
        dialogService.ShowChoiceAsync
        (
            $"游戏异常退出，是否尝试重新启动？\n\n退出码: 0x{exitCode:X8}",
            [
                new DialogButton<GameExitChoice>(GameExitChoice.Restart,      "重启", DialogButtonRole.Primary,   true),
                new DialogButton<GameExitChoice>(GameExitChoice.Close,        "关闭", DialogButtonRole.Secondary, false, true),
                new DialogButton<GameExitChoice>(GameExitChoice.DontAskAgain, "不再询问")
            ],
            GameExitChoice.Close,
            tone: DialogTone.Warning,
            toolActions: DialogToolActions.CopyDetails | DialogToolActions.GitHubIssue | DialogToolActions.Discord
        );

    public Task ShowCompanionAppFailureAsync
    (
        Exception exception
    ) =>
        dialogService.ShowExceptionAsync
        (
            exception,
            "CompanionApps",
            $"{DialogMessages.GENERIC_ERROR_EXPLANATION}\n\n这可能由杀毒软件引起，请检查日志并添加必要的排除项。"
        );

    public void SetBusy
    (
        bool isBusy
    ) =>
        dispatcher.Invoke
        (() =>
            {
                var host = Host;

                if (host == null)
                    return;

                host.IsEnabled = !isBusy;
            }
        );

    public void SetLoggingIn
    (
        bool isLoggingIn
    ) =>
        dispatcher.Invoke
        (() =>
            {
                var host = Host;

                if (host == null)
                    return;

                host.IsLoggingIn = isLoggingIn;
            }
        );

    public void HideLauncher() =>
        dispatcher.Invoke(() => Host?.HideLauncher());

    public void ActivateLauncher() =>
        dispatcher.Invoke(() => Host?.ActivateLauncher());

    public void RefreshGameVersion() =>
        dispatcher.Invoke(() => Host?.RefreshGameVersion());

    private static string FormatFailure
    (
        GameLaunchFailure failure
    ) =>
        string.IsNullOrWhiteSpace(failure.Actionable) ?
            failure.Summary :
            $"{failure.Summary}\n\n{failure.Actionable}";
}
