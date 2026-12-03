using XIVLauncher.Application.GameClientFiles;
using XIVLauncher.Login.Models;

namespace XIVLauncher.Application.Login;

public interface ILoginUseCase
{
    CancellationToken LoginCancellationToken { get; }

    Task StartLoginAsync(LoginRequest request);

    void CancelLogin();

    Task HandleGameClientFileTaskAsync(GameClientFileTaskKind kind);

    void RefreshQrCode();

    void HandleLoginAction(LoginAfterAction action);
}
