namespace XIVLauncher.Settings;

public sealed class PatchSettings
{
    /// <summary>安装补丁前是否询问</summary>
    public bool AskBeforePatchInstall { get; set; } = true;

    /// <summary>下载速度限制 (字节/秒), 0 表示无限制</summary>
    public long SpeedLimitBytes { get; set; }

    /// <summary>是否保留补丁文件</summary>
    public bool KeepPatches { get; set; }

    /// <summary>版本升级级别</summary>
    public int VersionUpgradeLevel { get; set; }

    /// <summary>是否跳过更新检查</summary>
    public bool EnableSkipUpdate { get; set; }
}
