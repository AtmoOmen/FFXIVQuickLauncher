namespace XIVLauncher.Application.GameLaunch;

public interface IGameLaunchPresenter
{
    Task ShowMessageAsync
    (
        string                title,
        string                message,
        GameLaunchMessageKind kind
    );

    Task<bool> ConfirmGamePatchInstallAsync();

    Task<bool> ConfirmContinueWithoutDalamudAsync
    (
        string message
    );

    Task<GameLaunchFailureChoice> ShowLaunchFailuresAsync
    (
        IReadOnlyList<GameLaunchFailure> failures
    );

    Task<GameExitChoice> ConfirmRestartAfterAbnormalExitAsync
    (
        uint exitCode
    );

    Task ShowCompanionAppFailureAsync
    (
        Exception exception
    );

    void SetBusy
    (
        bool isBusy
    );

    void SetLoggingIn
    (
        bool isLoggingIn
    );

    void HideLauncher();

    void ActivateLauncher();

    void RefreshGameVersion();
}
