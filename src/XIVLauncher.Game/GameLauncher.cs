using System.Diagnostics;
using System.Text.RegularExpressions;
using Serilog;
using XIVLauncher.Core.Constants;
using XIVLauncher.Core.Utilities;
using XIVLauncher.Game.Exceptions;
using XIVLauncher.Game.Utilities;

namespace XIVLauncher.Game;

public partial class GameLauncher : IGameLauncher
{
    public delegate Process? GameStarter
    (
        GameStartRequest request
    );

    public RestartMonitor RestartMonitor { get; } = new();
    public HttpClient     MockHTTPClient { get; } = new(new HttpClientHandler { UseCookies = true });

    public FFXIVProcess? LaunchGame
    (
        GameStarter       startGame,
        GameLaunchOptions options
    )
    {
        ArgumentNullException.ThrowIfNull(startGame);
        ArgumentNullException.ThrowIfNull(options);

        Log.Information("[Launcher] 启动游戏 (参数: {AdditionalArguments})", options.AdditionalArguments);

        var exePath     = Path.Combine(options.GamePath.FullName, "game", "ffxiv_dx11.exe");
        var environment = new Dictionary<string, string>();

        var argumentBuilder = new ArgumentBuilder()
                              .Append("-AppID",                     SdoInfos.APP_ID)
                              .Append("Dev.LobbyHost01",            options.ServerEndpoint.LobbyHost)
                              .Append("Dev.LobbyPort01",            "54994")
                              .Append("Dev.GMServerHost",           options.ServerEndpoint.GMServerHost)
                              .Append("Dev.SaveDataBankHost",       options.ServerEndpoint.SaveDataBankHost)
                              .Append("resetConfig",                "0")
                              .Append("DEV.MaxEntitledExpansionID", "1")
                              .Append("DEV.TestSID",                options.SessionID)
                              .Append("XL.SndaId",                  options.SndaID);

        if (options.SessionBridge is { PipeName.Length: > 0, AccessToken.Length: > 0 } sessionBridge)
        {
            argumentBuilder
                .Append("XL.GameSessionPipe",  sessionBridge.PipeName)
                .Append("XL.GameSessionToken", sessionBridge.AccessToken);
        }

        if (!string.IsNullOrEmpty(options.AdditionalArguments))
        {
            foreach (Match match in AdditionalArgumentsRegex().Matches(options.AdditionalArguments))
                argumentBuilder.Append(match.Groups["key"].Value, match.Groups["value"].Value);
        }

        if (!File.Exists(exePath))
            throw new BinaryNotPresentException(exePath);

        var workingDir = Path.Combine(options.GamePath.FullName, "game");
        var arguments = options.EncryptArguments ?
                            argumentBuilder.BuildEncrypted() :
                            argumentBuilder.Build();

        var process = startGame(new GameStartRequest(exePath, workingDir, arguments, environment, options.DPIAwareness));
        return process != null ?
                   new FFXIVProcess(process) :
                   null;
    }

    /// <summary>
    ///     假装以游戏官方启动器的身份下载资源
    /// </summary>
    public async Task<byte[]> DownloadAsLauncher
    (
        string url,
        string contentType = ""
    )
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);

        if (!string.IsNullOrEmpty(contentType))
            request.Headers.AddWithoutValidation("Accept", contentType);

        request.Headers.AddWithoutValidation("Accept-Encoding", "gzip, deflate");
        request.Headers.AddWithoutValidation("Accept-Language", "zh-CN");
        request.Headers.AddWithoutValidation
        (
            "User-Agent",
            "Mozilla/4.0 (compatible; MSIE 7.0; Windows NT 6.2; WOW64; Trident/7.0; .NET4.0C; .NET4.0E; .NET CLR 2.0.50727; .NET CLR 3.0.30729; .NET CLR 3.5.30729)"
        );
        request.Headers.AddWithoutValidation("Referer", Links.SDO_LAUNCHER_REFERER_URL);

        using var cts  = new CancellationTokenSource(DOWNLOAD_TIMEOUT);
        var       resp = await MockHTTPClient.SendAsync(request, cts.Token).ConfigureAwait(false);
        return await resp.Content.ReadAsByteArrayAsync(cts.Token).ConfigureAwait(false);
    }

    [GeneratedRegex(@"\s*(?<key>[^=]+)\s*=\s*(?<value>[^\s]+)\s*", RegexOptions.Compiled)]
    private static partial Regex AdditionalArgumentsRegex();

    #region 常量

    private static readonly TimeSpan DOWNLOAD_TIMEOUT = TimeSpan.FromSeconds(20);

    #endregion
}
