using System.Windows;
using XIVLauncher.Application.GameLaunch;
using XIVLauncher.Windows.Services;
using XIVLauncher.Windows.ViewModel.Main;

namespace XIVLauncher.Windows.Presenters;

internal sealed class WPFGameLaunchPresenter
(
    IUIDispatcher  dispatcher,
    IDialogService dialogService
) : IGameLaunchPresenter
{
    private const string LAUNCHER_TITLE = "XIVLauncherCN (Soil)";

    public MainWindowViewModel? Host { get; set; }

    public Task ShowMessageAsync
    (
        string                title,
        string                message,
        GameLaunchMessageKind kind
    ) =>
        InvokeAsync
        (() =>
            {
                dialogService.ShowMessage
                (
                    message,
                    string.IsNullOrWhiteSpace(title) ?
                        LAUNCHER_TITLE :
                        title,
                    MessageBoxButton.OK,
                    ToImage(kind)
                );

                return true;
            }
        );

    public Task<bool> ConfirmGamePatchInstallAsync() =>
        InvokeAsync
        (() =>
            {
                var result = dialogService.ShowMessage
                (
                    "检测到新的游戏补丁\n是否下载更新文件并安装?",
                    LAUNCHER_TITLE,
                    MessageBoxButton.YesNo
                );

                return result != MessageBoxResult.No;
            }
        );

    public Task<bool> ConfirmContinueWithoutDalamudAsync
    (
        string message
    ) =>
        InvokeAsync
        (() =>
            {
                var result = CustomMessageBox.Builder
                                             .NewFrom($"{message}\n点击确定将继续以不启用 Dalamud 的方式启动游戏")
                                             .WithImage(MessageBoxImage.Warning)
                                             .WithButtons(MessageBoxButton.OKCancel)
                                             .WithShowHelpLinks()
                                             .Show();

                return result == MessageBoxResult.OK;
            }
        );

    public Task<GameLaunchFailureChoice> ShowLaunchFailuresAsync
    (
        IReadOnlyList<GameLaunchFailure> failures
    ) =>
        InvokeAsync
        (() =>
            {
                var builder = new CustomMessageBox.Builder()
                              .WithImage(MessageBoxImage.Error)
                              .WithShowHelpLinks()
                              .WithShowDiscordLink()
                              .WithShowNewGitHubIssue()
                              .WithButtons(MessageBoxButton.YesNo)
                              .WithDefaultResult(MessageBoxResult.No)
                              .WithCancelResult(MessageBoxResult.No)
                              .WithYesButtonText("重试")
                              .WithNoButtonText("关闭");

                if (failures.Count == 1)
                {
                    var failure = failures[0];
                    var text = string.IsNullOrWhiteSpace(failure.Actionable) ?
                                   failure.Summary :
                                   $"{failure.Summary}\n\n{failure.Actionable}";

                    builder.WithText(text)
                           .WithDescription(failure.Description ?? string.Empty);
                }
                else
                {
                    builder.WithText("发生了多个错误");

                    for (var index = 0; index < failures.Count; index++)
                    {
                        var failure = failures[index];
                        builder.WithAppendText($"\n{index + 1}. {failure.Summary}");

                        if (!string.IsNullOrWhiteSpace(failure.Actionable))
                            builder.WithAppendText($"\n    => {failure.Actionable}");

                        if (string.IsNullOrWhiteSpace(failure.Description))
                            continue;

                        builder.WithAppendDescription($"########## 异常 {index + 1} ##########\n{failure.Description}\n\n");
                    }
                }

                if (failures.Any(failure => failure.Description != null))
                    builder.WithAppendSettingsDescription("Login");

                return builder.Show() switch
                {
                    MessageBoxResult.Yes    => GameLaunchFailureChoice.Retry,
                    MessageBoxResult.Cancel => GameLaunchFailureChoice.TerminateProcessesAndRetry,
                    _                       => GameLaunchFailureChoice.Close
                };
            }
        );

    public Task<GameExitChoice> ConfirmRestartAfterAbnormalExitAsync
    (
        uint exitCode
    ) =>
        InvokeAsync
        (() =>
            {
                var result = new CustomMessageBox.Builder()
                             .WithTextFormatted
                             (
                                 "游戏异常退出, 是否尝试重新启动?\n\n退出码: 0x{0:X8}",
                                 exitCode
                             )
                             .WithImage(MessageBoxImage.Exclamation)
                             .WithShowHelpLinks()
                             .WithShowDiscordLink()
                             .WithShowNewGitHubIssue()
                             .WithButtons(MessageBoxButton.YesNoCancel)
                             .WithDefaultResult(MessageBoxResult.Yes)
                             .WithCancelResult(MessageBoxResult.No)
                             .WithYesButtonText("重启")
                             .WithNoButtonText("关闭")
                             .WithCancelButtonText("不再询问")
                             .Show();

                return result switch
                {
                    MessageBoxResult.Yes    => GameExitChoice.Restart,
                    MessageBoxResult.Cancel => GameExitChoice.DontAskAgain,
                    _                       => GameExitChoice.Close
                };
            }
        );

    public Task ShowCompanionAppFailureAsync
    (
        Exception exception
    ) =>
        InvokeAsync
        (() =>
            {
                CustomMessageBox.Builder
                                .NewFrom(exception, "CompanionApps")
                                .WithAppendText("\n\n")
                                .WithAppendText("这可能由杀毒软件引起, 请检查日志并添加必要的排除项")
                                .Show();

                return true;
            }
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
                host.LoginPage.RefreshCommandStates();
                host.InjectPage.RefreshCommandStates();
            }
        );

    public void HideLauncher() =>
        dispatcher.Invoke(() => Host?.HideLauncher());

    public void ActivateLauncher() =>
        dispatcher.Invoke(() => Host?.ActivateLauncher());

    public void RefreshGameVersion() =>
        dispatcher.Invoke(() => Host?.RefreshGameVersion());

    private Task<T> InvokeAsync<T>
    (
        Func<T> func
    )
    {
        var completionSource = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var completed        = false;

        dispatcher.Invoke
        (() =>
            {
                try
                {
                    completionSource.TrySetResult(func());
                }
                catch (Exception ex)
                {
                    completionSource.TrySetException(ex);
                }
                finally
                {
                    completed = true;
                }
            }
        );

        if (!completed)
            completionSource.TrySetCanceled();

        return completionSource.Task;
    }

    private static MessageBoxImage ToImage
    (
        GameLaunchMessageKind kind
    ) =>
        kind switch
        {
            GameLaunchMessageKind.Information => MessageBoxImage.Information,
            GameLaunchMessageKind.Warning     => MessageBoxImage.Warning,
            GameLaunchMessageKind.Error       => MessageBoxImage.Error,
            _                                 => MessageBoxImage.Information
        };
}
