using XIVLauncher.Game.CompanionApp;

namespace XIVLauncher.Settings;

public sealed class CompanionAppSettings
{
    /// <summary>启动时附加的程序列表</summary>
    public List<CompanionAppEntry> CompanionAppList
    {
        get;
        set => field = [.. value.Where(x => !string.IsNullOrEmpty(x.CompanionApp.FilePath))];
    } = [];

    /// <summary>是否已提示过 GShade DXGI 问题</summary>
    public bool HasComplainedAboutGShadeDXGI { get; set; }
}
