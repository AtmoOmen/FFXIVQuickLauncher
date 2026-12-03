using XIVLauncher.Login.Models;

namespace XIVLauncher.Settings;

public sealed class LoginSettings
{
    /// <summary>选中的登录方式</summary>
    public LoginType SelectedLoginType { get; set; } = LoginType.Slide;

    /// <summary>是否自动登录最后一个账号</summary>
    public bool AutoLoginToLastAccount { get; set; } = true;

    /// <summary>新登录是否需要设备档案设置</summary>
    public bool RequireDeviceProfileSetupForNewLogin { get; set; }

    /// <summary>扫码登录前是否需要指定设备信息</summary>
    public bool RequireDeviceProfileSetupForQRCodeLogin { get; set; }
}
