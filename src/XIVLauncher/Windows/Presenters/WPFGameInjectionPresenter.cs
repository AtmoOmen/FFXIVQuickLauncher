using XIVLauncher.Application.GameLaunch;
using XIVLauncher.Windows.Services;

namespace XIVLauncher.Windows.Presenters;

internal sealed class WPFGameInjectionPresenter
(
    IDialogService         dialogService,
    IExternalLaunchService externalLaunchService
) : IGameInjectionPresenter
{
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

    public Task ShowMissingRedistsWarningAsync
    (
        string title,
        string message
    ) =>
        DalamudRedistsDialog.ShowMissingRedistsWarningAsync(dialogService, externalLaunchService, title, message);

    public Task ShowWarningAsync
    (
        string message
    ) =>
        dialogService.ShowWarningAsync(message);
}
