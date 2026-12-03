using System.Runtime.InteropServices;

namespace XIVLauncher.Settings;

[Serializable]
[StructLayout(LayoutKind.Sequential)]
public struct WindowPlacementPoint
{
    public int X;

    public int Y;
}
