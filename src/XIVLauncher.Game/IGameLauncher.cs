using XIVLauncher.Core;

namespace XIVLauncher.Game;

public interface IGameLauncher
{
    RestartMonitor RestartMonitor { get; }

    FFXIVProcess? LaunchGame
    (
        GameLauncher.GameStarter startGame,
        string                   sessionID,
        string                   sndaID,
        int                      gameSessionPort,
        GameServerEndpoint       serverEndpoint,
        string                   additionalArguments,
        DirectoryInfo            gamePath,
        bool                     encryptArguments,
        DPIAwareness             dpiAwareness
    );

    Task<byte[]> DownloadAsLauncher
    (
        string url,
        string contentType = ""
    );
}
