namespace XIVLauncher.Game;

public interface IGameLauncher
{
    FFXIVProcess? LaunchGame
    (
        GameLauncher.GameStarter startGame,
        GameLaunchOptions        options
    );

    Task<byte[]> DownloadAsLauncher
    (
        string url,
        string contentType = ""
    );
}
