using XIVLauncher.Core;
using XIVLauncher.Game;

namespace XIVLauncher.Settings;

public sealed class GameSettings
{
    /// <summary>盛趣游戏安装路径</summary>
    public DirectoryInfo? GamePath { get; set; }

    /// <summary>WeGame 游戏安装路径</summary>
    public DirectoryInfo? WeGamePath { get; set; }

    /// <summary>补丁文件存储路径</summary>
    public DirectoryInfo PatchPath { get; set; } = null!;

    /// <summary>附加启动参数</summary>
    public string AdditionalLaunchArgs { get; set; } = string.Empty;

    /// <summary>选中的服务器索引</summary>
    public int SelectedServer { get; set; }

    /// <summary>是否启用快速登录</summary>
    public bool FastLogin { get; set; } = true;

    /// <summary>是否加密启动参数 V2</summary>
    public bool EncryptArgumentsV2 { get; set; } = true;

    /// <summary>DPI 感知模式</summary>
    public DPIAwareness DPIAwareness { get; set; } = DPIAwareness.Aware;

    /// <summary>是否将非零退出码视为失败</summary>
    public bool TreatNonZeroExitCodeAsFailure { get; set; }

    /// <summary>游戏退出时是否关闭启动器</summary>
    public bool ExitLauncherWhenGameExit { get; set; }

    public DirectoryInfo? GetGamePath
    (
        XIVAccountType accountType
    ) =>
        accountType switch
        {
            XIVAccountType.Sdo    => GamePath,
            XIVAccountType.WeGame => WeGamePath,
            _                     => throw new ArgumentOutOfRangeException(nameof(accountType), accountType, "未知账号类型")
        };
}
