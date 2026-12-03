using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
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
    private static readonly IPEndPoint DefaultLoopbackEndpoint = new(IPAddress.Loopback, 0);

    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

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

    public static void Unzip7ZAsset(string path, string output, string resourcesPath)
    {
        Log.Information("[DUPDATE] 正在解压 7z 包...");

        try
        {
            var unzipPath = Path.Combine(resourcesPath, "7zr.exe");

            var psi = new ProcessStartInfo
            {
                FileName        = unzipPath,
                Arguments       = $"x -y -bso0 -bsp0 -o\"{output}\" \"{path}\"",
                UseShellExecute = false,
                CreateNoWindow  = true
            };

            var proc = Process.Start(psi);

            if (proc != null)
            {
                proc.WaitForExit();

                if (proc.ExitCode == 0)
                {
                    Log.Information("[DUPDATE] 7z 解压完成。");
                    return;
                }

                Log.Warning("[DUPDATE] 系统 7z 解压失败，退出码 {ExitCode}，回退到托管解压。", proc.ExitCode);
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[DUPDATE] 系统 7z 不可用，回退到托管解压。");
        }

        using (var archive = ArchiveFactory.OpenArchive(path))
            archive.WriteToDirectory(output, new ExtractionOptions { ExtractFullPath = true, Overwrite = true });
        Log.Information("[DUPDATE] 托管解压完成。");
    }

    public static int GetAvailablePort()
    {
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);

        socket.Bind(DefaultLoopbackEndpoint);
        return ((IPEndPoint)socket.LocalEndPoint!).Port;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "GetDiskFreeSpaceExW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetDiskFreeSpaceEx
    (
        string    lpDirectoryName,
        out ulong lpFreeBytesAvailable,
        out ulong lpTotalNumberOfBytes,
        out ulong lpTotalNumberOfFreeBytes
    );

    public static long GetDiskFreeSpace(DirectoryInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);

        ulong dummy = 0;

        if (!GetDiskFreeSpaceEx(info.Root.FullName, out var freeSpace, out dummy, out dummy))
            throw new Win32Exception(Marshal.GetLastWin32Error());

        return (long)freeSpace;
    }

    public static string GetVersion()
    {
        var assembly  = Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly();
        var attribute = (AssemblyInformationalVersionAttribute)Attribute.GetCustomAttribute(assembly, typeof(AssemblyInformationalVersionAttribute))!;
        var name      = (AssemblyProductAttribute)Attribute.GetCustomAttribute(assembly,              typeof(AssemblyProductAttribute))!;
        Console.WriteLine(name.Product + " v" + attribute.InformationalVersion);
        return name.Product + " v" + attribute.InformationalVersion;
    }
}
