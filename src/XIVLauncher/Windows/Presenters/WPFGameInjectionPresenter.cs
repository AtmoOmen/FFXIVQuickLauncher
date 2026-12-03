using System.Windows;
using XIVLauncher.Application.GameLaunch;
using XIVLauncher.Windows.Services;

namespace XIVLauncher.Windows.Presenters;

internal sealed class WPFGameInjectionPresenter
(
    IUIDispatcher  dispatcher,
    IDialogService dialogService
) : IGameInjectionPresenter
{
    private const string LAUNCHER_TITLE = "XIVLauncherCN (Soil)";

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
                    kind switch
                    {
                        GameLaunchMessageKind.Warning => MessageBoxImage.Warning,
                        GameLaunchMessageKind.Error   => MessageBoxImage.Error,
                        _                             => MessageBoxImage.Information
                    }
                );

                return true;
            }
        );

    public Task ShowWarningAsync
    (
        string message
    ) =>
        InvokeAsync
        (() =>
            {
                dialogService.ShowMessage(message, LAUNCHER_TITLE, MessageBoxButton.OK, MessageBoxImage.Warning);

                return true;
            }
        );

    private Task InvokeAsync
    (
        Func<bool> func
    )
    {
        var completionSource = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        dispatcher.Invoke
        (() =>
            {
                try
                {
                    func();
                    completionSource.TrySetResult();
                }
                catch (Exception ex)
                {
                    completionSource.TrySetException(ex);
                }
            }
        );

        return completionSource.Task;
    }
}
