namespace XIVLauncher.Application.GameLaunch;

public interface IGameLaunchPresenter
{
    Task ShowMessageAsync
    (
        string                title,
        string                message,
        GameLaunchMessageKind kind
    );

    Task ShowMissingRedistsWarningAsync
    (
        string title,
        string message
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

    void SetLoggingIn
    (
        bool isLoggingIn
    );

    void HideLauncher();

    void RefreshGameVersion();
}
