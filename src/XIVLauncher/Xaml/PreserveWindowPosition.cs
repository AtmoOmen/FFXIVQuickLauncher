using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using XIVLauncher.Settings;

namespace XIVLauncher.Xaml;

public static class PreserveWindowPosition
{
    private const int SW_SHOWNORMAL = 1;

    /// <summary>
    ///     设置存储, 未注入时静默跳过窗口位置读写.
    /// </summary>
    public static ISettingsStore? SettingsStore { get; set; }

    public static void RestorePosition
    (
        Window window
    )
    {
        var storedPlacement = SettingsStore?.Settings.UI.MainWindowPlacement;

        if (storedPlacement is null)
            return;

        var placement = storedPlacement.Value;
        placement.length  = Marshal.SizeOf<WindowPlacement>();
        placement.flags   = 0;
        placement.showCmd = SW_SHOWNORMAL;

        var hwnd = new WindowInteropHelper(window).Handle;
        SetWindowPlacement(hwnd, ref placement);
    }

    public static void SaveWindowPosition
    (
        Window window
    )
    {
        var settingsStore = SettingsStore;

        if (settingsStore is null)
            return;

        var hwnd = new WindowInteropHelper(window).Handle;
        GetWindowPlacement(hwnd, out var placement);

        placement.showCmd                             = SW_SHOWNORMAL;

        var updatedPlacement = placement;
        settingsStore.Update(settings => settings.UI.MainWindowPlacement = updatedPlacement);
    }

    [DllImport("user32.dll")]
    private static extern bool SetWindowPlacement
    (
        nint                     hWnd,
        [In] ref WindowPlacement lpwndpl
    );

    [DllImport("user32.dll")]
    private static extern bool GetWindowPlacement
    (
        nint                hWnd,
        out WindowPlacement lpwndpl
    );
}
