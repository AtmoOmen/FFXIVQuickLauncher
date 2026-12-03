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
        string                   areaID,
        string                   lobbyHost,
        string                   gmHost,
        string                   dbHost,
        string                   areasInfo,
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
