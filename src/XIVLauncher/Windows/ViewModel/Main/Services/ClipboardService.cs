using System.Runtime.InteropServices;
using Serilog;

namespace XIVLauncher.Windows.ViewModel.Main.Services;

/// <summary>
///     剪贴板写入服务, 剪贴板被占用时按固定间隔重试
/// </summary>
public static partial class ClipboardService
{
    private const int  MAX_ATTEMPTS       = 40;
    private const int  ASYNC_MAX_ATTEMPTS = 20;
    private const int  RETRY_DELAY_MS     = 50;
    private const uint CF_UNICODETEXT     = 13;
    private const uint GMEM_MOVABLE       = 0x0002;

    public static bool TrySetText(string text)
    {
        for (var attempt = 0; attempt < MAX_ATTEMPTS; attempt++)
        {
            if (TrySetTextOnce(text))
                return true;

            Thread.Sleep(RETRY_DELAY_MS);
        }

        Log.Warning("复制账号信息到剪贴板失败: 剪贴板持续被占用");
        return false;
    }

    public static async Task<bool> TrySetTextAsync
    (
        string            text,
        CancellationToken cancellationToken = default
    )
    {
        for (var attempt = 0; attempt < ASYNC_MAX_ATTEMPTS; attempt++)
        {
            if (await Task.Run(() => TrySetTextOnce(text), cancellationToken).ConfigureAwait(false))
                return true;

            await Task.Delay(RETRY_DELAY_MS, cancellationToken).ConfigureAwait(false);
        }

        Log.Warning("写入剪贴板失败: 剪贴板持续被占用");
        return false;
    }

    private static bool TrySetTextOnce(string text)
    {
        if (!OpenClipboard(nint.Zero))
            return false;

        try
        {
            if (!EmptyClipboard())
                return false;

            // CF_UNICODETEXT 要求 GMEM_MOVABLE 全局内存, 含结尾 null 字符
            var byteCount = (text.Length + 1) * 2;
            var hGlobal   = GlobalAlloc(GMEM_MOVABLE, (UIntPtr)byteCount);
            if (hGlobal == nint.Zero)
                return false;

            var target = GlobalLock(hGlobal);

            if (target == nint.Zero)
            {
                GlobalFree(hGlobal);
                return false;
            }

            try
            {
                Marshal.Copy(text.ToCharArray(), 0, target, text.Length);
                Marshal.WriteInt16(target, text.Length * 2, 0);
            }
            finally
            {
                GlobalUnlock(hGlobal);
            }

            if (SetClipboardData(CF_UNICODETEXT, hGlobal) == nint.Zero)
            {
                // 设置失败时系统未接管内存, 需自行释放
                GlobalFree(hGlobal);
                return false;
            }

            // 设置成功后系统接管 hGlobal, 不可再释放
            return true;
        }
        finally
        {
            CloseClipboard();
        }
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool OpenClipboard(nint hWndNewOwner);

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial void CloseClipboard();

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EmptyClipboard();

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial nint SetClipboardData(uint uFormat, nint hMem);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint GlobalAlloc(uint uFlags, UIntPtr dwBytes);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint GlobalLock(nint hMem);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial void GlobalUnlock(nint hMem);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial void GlobalFree(nint hMem);
}
