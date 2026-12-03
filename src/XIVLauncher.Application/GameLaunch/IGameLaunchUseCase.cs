using XIVLauncher.Game;
using XIVLauncher.Login.Models;

namespace XIVLauncher.Application.GameLaunch;

public interface IGameLaunchUseCase
{
    Task<FFXIVProcess?> StartGameAsync
    (
        GameLaunchContext context,
        bool              forceNoDalamud,
        bool              noThird,
        bool              noPlugins,
        CancellationToken cancellationToken = default
    );

    Task<bool> LaunchGameWithRetryLoopAsync
    (
        GameLaunchContext context,
        LoginAfterAction  action,
        CancellationToken cancellationToken = default
    );

    Task<bool> InstallGamePatchAsync
    (
        bool              confirmInstallation,
        CancellationToken cancellationToken = default
    );
}
