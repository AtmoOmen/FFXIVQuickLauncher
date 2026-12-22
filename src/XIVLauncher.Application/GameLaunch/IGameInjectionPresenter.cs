namespace XIVLauncher.Application.GameLaunch;

public interface IGameInjectionPresenter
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

    Task ShowWarningAsync
    (
        string message
    );
}
