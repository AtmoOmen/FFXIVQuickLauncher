using XIVLauncher.Core;

namespace XIVLauncher.Game;

public sealed record GameLaunchOptions
{
    public required string SessionID { get; init; }

    public required string SndaID { get; init; }

    public required GameServerEndpoint ServerEndpoint { get; init; }

    public string? AreaID { get; init; }

    public required string AdditionalArguments { get; init; }

    public required DirectoryInfo GamePath { get; init; }

    public required bool EncryptArguments { get; init; }

    public required DPIAwareness DPIAwareness { get; init; }

    public GameSessionBridgeEndpoint? SessionBridge { get; init; }
}
