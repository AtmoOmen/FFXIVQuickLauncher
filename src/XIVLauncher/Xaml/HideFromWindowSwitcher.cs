using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace XIVLauncher.Xaml;

internal class HideFromWindowSwitcher
{
    public static void Hide(Window window)
    {
        var wndHelper = new WindowInteropHelper(window);

        var exStyle = (int)GetWindowLong(wndHelper.Handle, (int)GetWindowLongFields.GWL_EXSTYLE);

        exStyle |= (int)ExtendedWindowStyles.WS_EX_TOOLWINDOW;
        SetWindowLong(wndHelper.Handle, (int)GetWindowLongFields.GWL_EXSTYLE, exStyle);
    }

    [DllImport("user32.dll")]
    private static extern nint GetWindowLong(nint hWnd, int nIndex);

    private static nint SetWindowLong(nint hWnd, int nIndex, nint dwNewLong)
    {
        var error  = 0;
        var result = nint.Zero;
        // Win32 SetWindowLong doesn't clear error on success
        SetLastError(0);

        if (nint.Size == 4)
        {
            // use SetWindowLong
            var tempResult = IntSetWindowLong(hWnd, nIndex, IntPtrToInt32(dwNewLong));
            error  = Marshal.GetLastWin32Error();
            result = new nint(tempResult);
        }
        else
        {
            // use SetWindowLongPtr
            result = IntSetWindowLongPtr(hWnd, nIndex, dwNewLong);
            error  = Marshal.GetLastWin32Error();
        }

        if (result == nint.Zero && error != 0)
            throw new Win32Exception(error);

        return result;
    }

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr", SetLastError = true)]
    private static extern nint IntSetWindowLongPtr(nint hWnd, int nIndex, nint dwNewLong);

    [DllImport("user32.dll", EntryPoint = "SetWindowLong", SetLastError = true)]
    private static extern int IntSetWindowLong(nint hWnd, int nIndex, int dwNewLong);

    private static int IntPtrToInt32(nint intPtr) =>
        unchecked((int)intPtr.ToInt64());

    [DllImport("kernel32.dll", EntryPoint = "SetLastError")]
    private static extern void SetLastError(int dwErrorCode);

    [Flags]
    private enum ExtendedWindowStyles
    {
        // ...
        WS_EX_TOOLWINDOW = 0x00000080
        // ...
    }

    private enum GetWindowLongFields
    {
        // ...
        GWL_EXSTYLE = -20
        // ...
    }
}
