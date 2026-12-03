namespace XIVLauncher.Application.GameLaunch;

public interface IGameInjectionPresenter
{
    Task ShowMessageAsync
    (
        string                title,
        string                message,
        GameLaunchMessageKind kind
    );

    Task ShowWarningAsync
    (
        string message
    );
}
