namespace XIVLauncher.Application.GameClientFiles;

public interface IGameFileTaskSession : IAsyncDisposable
{
    void Show();

    void ApplySnapshot
    (
        GameClientFileTaskSnapshot snapshot
    );

    void SetCancelHandler
    (
        Action? cancelHandler
    );

    Task<GameClientFileTaskWindowAction> WaitForChoiceAsync
    (
        GameClientFileTaskSnapshot snapshot
    );

    Task WaitForCloseAsync
    (
        GameClientFileTaskSnapshot snapshot
    );
}
