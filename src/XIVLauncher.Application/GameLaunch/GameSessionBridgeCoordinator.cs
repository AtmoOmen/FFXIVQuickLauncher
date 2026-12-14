using Serilog;
using XIVLauncher.Login.Models;
using XIVLauncher.Login.Session;

namespace XIVLauncher.Application.GameLaunch;

public sealed class GameSessionBridgeCoordinator
(
    ILoginSessionService loginSessionService
)
{
    public GameSessionBridge? TryStart
    (
        GameLaunchContext context
    )
    {
        ArgumentNullException.ThrowIfNull(context);

        var oauthLogin = context.LoginResult.OAuthLogin;

        if (oauthLogin == null                        ||
            string.IsNullOrWhiteSpace(oauthLogin.TGT) ||
            string.IsNullOrWhiteSpace(oauthLogin.GUID))
            return null;

        try
        {
            return new GameSessionBridge(context, loginSessionService);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[GameSessionBridge] 启动本地会话桥接失败，本次游戏内无法自动刷新登录票据");
            return null;
        }
    }
}
