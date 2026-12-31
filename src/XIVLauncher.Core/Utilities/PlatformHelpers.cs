using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Serilog;
using SharpCompress.Archives;
using SharpCompress.Common;

namespace XIVLauncher.Core.Utilities;

public static partial class PlatformHelpers
{
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const long MAX_LZMA_DICTIONARY_SIZE          = 512L * 1024 * 1024;

    static PlatformHelpers()
    {
        DictionarySizeLimits.Lzma  = Math.Max(DictionarySizeLimits.Lzma,  MAX_LZMA_DICTIONARY_SIZE);
        DictionarySizeLimits.Lzma2 = Math.Max(DictionarySizeLimits.Lzma2, MAX_LZMA_DICTIONARY_SIZE);
    }

    public static void BringProcessForeground(int pid)
    {
        const int SW_RESTORE = 9;

        try
        {
            var process = Process.GetProcessById(pid);
            var hWnd    = process.MainWindowHandle;
            if (hWnd == nint.Zero)
                return;

            if (IsIconic(hWnd))
                ShowWindow(hWnd, SW_RESTORE);

            SetForegroundWindow(hWnd);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[PlatformHelper] 尝试将 {pid} 进程带往前台失败", pid);
        }

        return;

        [DllImport("user32.dll")]
        static extern bool SetForegroundWindow(nint hWnd);

        [DllImport("user32.dll")]
        static extern bool ShowWindow(nint hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        static extern bool IsIconic(nint hWnd);
    }

    public static string? GetProcessExecutablePath(Process process)
    {
        using var processHandle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, process.Id);
        if (processHandle.IsInvalid)
            return null;

        var imageName = new StringBuilder(1024);
        var size      = (uint)imageName.Capacity;

        return QueryFullProcessImageName(processHandle, 0, imageName, ref size) ?
                   imageName.ToString() :
                   null;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, int processId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageName(SafeProcessHandle process, uint flags, StringBuilder imageName, ref uint size);

    public static string GetTempFileName() =>
        Path.Combine(Path.GetTempPath(), "xivlauncher_" + Guid.NewGuid());

    public static void DeleteAndRecreateDirectory(DirectoryInfo dir)
    {
        if (dir.Exists)
            dir.Delete(true);

        dir.Create();
    }

    public static void CopyFilesRecursively(DirectoryInfo source, DirectoryInfo target)
    {
        foreach (var dir in source.GetDirectories())
            CopyFilesRecursively(dir, target.CreateSubdirectory(dir.Name));

        foreach (var file in source.GetFiles())
            file.CopyTo(Path.Combine(target.FullName, file.Name));
    }

    public static bool IsElevated() =>
        new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

    public static bool IsWindowsErrorCancelled(Win32Exception exception) =>
        exception.NativeErrorCode == 1223;

    public static void Unzip7ZAsset(string path, string output)
    {
        Log.Information("[DUPDATE] 正在解压 7z 包...");

        using (var archive = ArchiveFactory.OpenArchive(path))
            archive.WriteToDirectory(output, new ExtractionOptions { ExtractFullPath = true, Overwrite = true });

        Log.Information("[DUPDATE] 7z 解压完成。");
    }
}
