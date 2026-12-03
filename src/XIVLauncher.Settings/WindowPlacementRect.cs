using System.Runtime.InteropServices;

namespace XIVLauncher.Settings;

[Serializable]
[StructLayout(LayoutKind.Sequential)]
public struct WindowPlacementRect
{
    public int Left;

    public int Top;

    public int Right;

    public int Bottom;
}
