using System.Runtime.InteropServices;
using Serilog;

namespace XIVLauncher.GamePatch;

internal sealed class NativeXdeltaBridge : IDisposable
{
    private const int FLAG_ALLOW_IN_PLACE = 1 << 0;
    private const int FLAG_COMPUTE_MD5    = 1 << 1;
    private const int MD5_SIZE            = 16;

    private readonly nint                 libraryHandle;
    private readonly ApplyPatchDelegate   applyPatch;
    private readonly GetLastErrorDelegate getLastError;
    private readonly ProgressDelegate     progressDelegate;

    private bool isDisposed;

    public NativeXdeltaBridge
    (
        string libraryPath
    )
    {
        if (!File.Exists(libraryPath))
            throw new FileNotFoundException("缺少 V3 差分模块", libraryPath);

        libraryHandle    = NativeLibrary.Load(libraryPath);
        applyPatch       = Marshal.GetDelegateForFunctionPointer<ApplyPatchDelegate>(NativeLibrary.GetExport(libraryHandle,   "xdelta_apply_patch"));
        getLastError     = Marshal.GetDelegateForFunctionPointer<GetLastErrorDelegate>(NativeLibrary.GetExport(libraryHandle, "xdelta_bridge_get_last_error_utf8"));
        progressDelegate = OnProgress;
    }

    public static string ResolveLibraryPath
    (
        string directory
    )
    {
        var candidate = Path.Combine(directory, LIBRARY_FILE_NAME);

        return File.Exists(candidate) ?
                   candidate :
                   Path.Combine(AppContext.BaseDirectory, LIBRARY_FILE_NAME);
    }

    public void Dispose()
    {
        if (isDisposed)
            return;

        isDisposed = true;
        NativeLibrary.Free(libraryHandle);
    }

    public unsafe VCDIFFApplyResult Apply
    (
        string             sourcePath,
        ReadOnlySpan<byte> delta,
        string             targetPath,
        long               expectedSize,
        bool               allowInPlace,
        bool               computeMd5,
        IProgress<double>? progress,
        CancellationToken  cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var tempPath  = string.Concat(targetPath, TEMP_EXTENSION);
        var directory = Path.GetDirectoryName(targetPath);
        var flags = (uint)((allowInPlace ?
                                FLAG_ALLOW_IN_PLACE :
                                0) |
                           (computeMd5 ?
                                FLAG_COMPUTE_MD5 :
                                0));
        var digest      = new byte[MD5_SIZE];
        var stats       = new NativeApplyStats();
        var relay       = new ProgressRelay(progress);
        var relayHandle = GCHandle.Alloc(relay);

        int result;

        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        if (expectedSize > 0)
        {
            var requiredSpace = allowInPlace switch
            {
                true when File.Exists(targetPath) => Math.Max(0, expectedSize - new FileInfo(targetPath).Length),
                false                             => expectedSize,
                _                                 => 0
            };

            if (requiredSpace > 0)
                EnsureFreeSpace(targetPath, requiredSpace);
        }

        try
        {
            fixed (byte* deltaPointer = delta)
            {
                result = applyPatch
                (
                    sourcePath,
                    deltaPointer,
                    (nuint)delta.Length,
                    targetPath,
                    tempPath,
                    expectedSize,
                    flags,
                    Marshal.GetFunctionPointerForDelegate(progressDelegate),
                    GCHandle.ToIntPtr(relayHandle),
                    digest,
                    ref stats
                );
            }
        }
        finally
        {
            relayHandle.Free();
        }

        if (result != 0)
        {
            SafeDelete(tempPath);

            var message = Marshal.PtrToStringUTF8(getLastError()) ?? $"返回码 {result}";
            throw new IOException($"V3 差分合并失败: {message}");
        }

        if (stats.UsedInPlace == 0)
        {
            ClearReadOnlyAttribute(targetPath);
            File.Move(tempPath, targetPath, true);
        }

        var appliedInfo = new FileInfo(targetPath);

        if (expectedSize > 0 && appliedInfo.Length != expectedSize)
            throw new InvalidDataException($"V3 差分产物大小不匹配: 期望 {expectedSize}, 实际 {appliedInfo.Length}, 目标 {targetPath}");

        if (!computeMd5)
            return new VCDIFFApplyResult
            {
                UsedInPlace      = stats.UsedInPlace != 0,
                TotalTargetBytes = (long)stats.TotalTargetBytes,
                SkippedBytes     = (long)stats.SkippedBytes,
                WrittenBytes     = (long)stats.WrittenBytes,
                TotalWindows     = (int)stats.TotalWindows,
                ModifiedWindows  = (int)stats.ModifiedWindows,
                Digest           = []
            };

        return new VCDIFFApplyResult
        {
            UsedInPlace      = stats.UsedInPlace != 0,
            TotalTargetBytes = (long)stats.TotalTargetBytes,
            SkippedBytes     = (long)stats.SkippedBytes,
            WrittenBytes     = (long)stats.WrittenBytes,
            TotalWindows     = (int)stats.TotalWindows,
            ModifiedWindows  = (int)stats.ModifiedWindows,
            Digest           = digest
        };
    }

    private static void EnsureFreeSpace
    (
        string targetPath,
        long   expectedSize
    )
    {
        var root = Path.GetPathRoot(Path.GetFullPath(targetPath));

        if (string.IsNullOrEmpty(root))
            return;

        var available = new DriveInfo(root).AvailableFreeSpace;

        if (available < expectedSize + FREE_SPACE_RESERVE_BYTES)
            throw new IOException($"磁盘空间不足, 需要 {expectedSize + FREE_SPACE_RESERVE_BYTES} 字节, 可用 {available} 字节, 路径 {root}");
    }

    private static void ClearReadOnlyAttribute
    (
        string path
    )
    {
        if (!File.Exists(path))
            return;

        var attributes = File.GetAttributes(path);

        if ((attributes & FileAttributes.ReadOnly) != 0)
            File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
    }

    private static void SafeDelete
    (
        string path
    )
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning(ex, "[VCDIFFClient] 无法删除差分临时文件 {Path}", path);
        }
    }

    private static void OnProgress
    (
        ulong processed,
        ulong total,
        nint  userData
    )
    {
        if (userData == nint.Zero)
            return;

        if (GCHandle.FromIntPtr(userData).Target is ProgressRelay relay)
            relay.Report(processed, total);
    }

    private sealed class ProgressRelay
    (
        IProgress<double>? progress
    )
    {
        private double lastReported = -1;

        public void Report
        (
            ulong processed,
            ulong total
        )
        {
            if (progress == null || total == 0)
                return;

            var fraction = Math.Clamp((double)processed / total, 0, 1);

            if (Math.Abs(fraction - lastReported) < PROGRESS_EPSILON)
                return;

            lastReported = fraction;
            progress.Report(fraction);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeApplyStats
    {
        public uint  UsedInPlace;
        public uint  Reserved;
        public ulong TotalTargetBytes;
        public ulong SkippedBytes;
        public ulong WrittenBytes;
        public uint  TotalWindows;
        public uint  ModifiedWindows;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void ProgressDelegate
    (
        ulong processed,
        ulong total,
        nint  userData
    );

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private unsafe delegate int ApplyPatchDelegate
    (
        [MarshalAs(UnmanagedType.LPUTF8Str)] string sourcePath,
        byte*                                       deltaData,
        nuint                                       deltaSize,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string targetPath,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string tempPath,
        long                                        expectedSize,
        uint                                        flags,
        nint                                        progressCallback,
        nint                                        userData,
        [Out] byte[]                                digest,
        ref   NativeApplyStats                      stats
    );

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nint GetLastErrorDelegate();

    #region Constants

    private const string LIBRARY_FILE_NAME        = "xivlauncher_xdelta_shim.dll";
    private const string TEMP_EXTENSION           = ".tmp";
    private const long   FREE_SPACE_RESERVE_BYTES = 64L * 1024 * 1024;
    private const double PROGRESS_EPSILON         = 0.001;

    #endregion
}
