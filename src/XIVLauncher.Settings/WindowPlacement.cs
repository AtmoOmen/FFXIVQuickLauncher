using System.Runtime.InteropServices;

namespace XIVLauncher.Settings;

/// <summary>
///     与 Win32 WINDOWPLACEMENT 同构的窗口位置快照, 字段名保持与历史配置一致以便无损反序列化.
/// </summary>
[Serializable]
[StructLayout(LayoutKind.Sequential)]
public struct WindowPlacement
{
    public int length;

    public int flags;

    public int showCmd;

    public WindowPlacementPoint minPosition;

    public WindowPlacementPoint maxPosition;

    public WindowPlacementRect normalPosition;
}
