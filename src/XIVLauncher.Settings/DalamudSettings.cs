using XIVLauncher.Dalamud;

namespace XIVLauncher.Settings;

public sealed class DalamudSettings
{
    /// <summary>是否启用 Dalamud 插件系统</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Dalamud 加载方式</summary>
    public DalamudLoadMethod LoadMethod
    {
        get => field == DalamudLoadMethod.DllInject ?
                   DalamudLoadMethod.EntryPoint :
                   field;
        set => field = value == DalamudLoadMethod.DllInject ?
                           DalamudLoadMethod.EntryPoint :
                           value;
    } = DalamudLoadMethod.EntryPoint;

    /// <summary>Dalamud 注入延迟 (毫秒)</summary>
    public decimal InjectionDelayMS { get; set; }

    /// <summary>是否启用手动注入自动注入</summary>
    public bool ManualInjectAutoInjectEnabled { get; set; }

    /// <summary>手动注入延迟 (毫秒)</summary>
    public decimal ManualInjectDelayMs { get; set; }
}
