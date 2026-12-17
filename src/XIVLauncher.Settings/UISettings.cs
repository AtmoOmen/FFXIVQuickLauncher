namespace XIVLauncher.Settings;

public sealed class UISettings
{
    /// <summary>主窗口位置和状态</summary>
    public WindowPlacement? MainWindowPlacement { get; set; }

    /// <summary>界面外观模式（旧用户默认深色）</summary>
    public AppearanceMode AppearanceMode { get; set; } = AppearanceMode.Dark;

    /// <summary>界面强调色（旧用户默认原版橙）</summary>
    public ThemeAccent Accent { get; set; } = ThemeAccent.Orange;
}
