using XIVLauncher.Game;

namespace XIVLauncher.Login.Models;

public enum LoginType
{
    /// <summary>
    ///     静态密码登录
    /// </summary>
    Static,

    /// <summary>
    ///     一键登录
    /// </summary>
    Slide,

    /// <summary>
    ///     扫码登录
    /// </summary>
    QRCode,

    /// <summary>
    ///     WeGame 登录
    /// </summary>
    WeGame,

    /// <summary>
    ///     快速登录会话
    /// </summary>
    QuickLogin
}

public static class LoginTypeExtensions
{
    extension(LoginType loginType)
    {
        public XIVAccountType ToAccountType() =>
            loginType switch
            {
                LoginType.WeGame                                        => XIVAccountType.WeGame,
                LoginType.Static or LoginType.Slide or LoginType.QRCode => XIVAccountType.Sdo,
                _                                                       => throw new ArgumentOutOfRangeException(nameof(loginType), loginType, "未知登录类型")
            };

        public XIVAccountType ToAccountType(XIVAccountType quickLoginAccountType) =>
            loginType == LoginType.QuickLogin ?
                quickLoginAccountType :
                loginType.ToAccountType();
    }
}
