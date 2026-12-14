namespace XIVLauncher.Game;

public interface IGameLauncher
{
    RestartMonitor RestartMonitor { get; }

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
