using Serilog;
using XIVLauncher.Core.Network;
using XIVLauncher.Core.Utilities;

namespace XIVLauncher.Game.Runtime;

public static class CefRuntimeManager
{
    public static DirectoryInfo GetCefRootDirectory
    (
        DirectoryInfo addonDirectory
    ) =>
        new(Path.Combine(addonDirectory.FullName, "WebRuntimes", "cef"));

    public static string? ReadRequiredVersion
    (
        DirectoryInfo dalamudVersionDirectory
    )
    {
        var versionFile = new FileInfo(Path.Combine(dalamudVersionDirectory.FullName, REQUIRED_VERSION_FILE_NAME));
        if (!versionFile.Exists)
            return null;

        var raw = File.ReadAllText(versionFile.FullName).Trim();
        if (string.IsNullOrWhiteSpace(raw) || !IsSafeVersionToken(raw))
        {
            Log.Warning("[CefRuntime] 无效的 CEF 运行时版本声明: {Version}", raw);
            return null;
        }

        return raw;
    }

    public static async Task EnsureRuntimeAsync
    (
        DirectoryInfo                 cefRootDirectory,
        string                        version,
        Action<string>?               setLoadingMessage = null,
        Action<long?, long, double?>? reportProgress    = null,
        CancellationToken             cancellationToken = default
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        if (!IsSafeVersionToken(version))
            throw new ArgumentException($"无效的 CEF 运行时版本号: {version}", nameof(version));

        Log.Information("[CefRuntime] 开始检查 CEF 运行时 {Version} 完整性", version);

        if (!cefRootDirectory.Exists)
            cefRootDirectory.Create();

        var versionDir = new DirectoryInfo(Path.Combine(cefRootDirectory.FullName, version));
        if (IsVersionComplete(versionDir, version))
        {
            Log.Information("[CefRuntime] CEF 运行时已是最新版本: {Version}", version);
            CleanUpOldVersions(cefRootDirectory, version);
            return;
        }

        Log.Information("[CefRuntime] 需要更新 CEF 运行时: 目标={Version}", version);
        setLoadingMessage?.Invoke("正在更新 WebView 运行时...");

        var downloadPath = PlatformHelpers.GetTempFileName();
        var stagingDir   = Path.Combine(cefRootDirectory.FullName, $"{version}.tmp");

        try
        {
            var packageBaseAddress =
                await DotNetRuntimeManager.GetPackageBaseAddressAsync(cancellationToken).ConfigureAwait(false);
            var nupkgURL           = $"{packageBaseAddress}/{PACKAGE_ID}/{version}/{PACKAGE_ID}.{version}.nupkg";

            Log.Information("[CefRuntime] 正在下载 CEF 运行时 {PackageId} v{Version}", PACKAGE_ID, version);
            using var downloader = new HTTPClientDownloadWithProgress([(nupkgURL, downloadPath)]);
            if (reportProgress != null)
            {
                downloader.ProgressChanged +=
                    (size, downloaded, progress) => reportProgress(size, downloaded, progress);
            }

            await downloader.Download(cancellationToken).ConfigureAwait(false);

            if (Directory.Exists(stagingDir))
                Directory.Delete(stagingDir, true);
            Directory.CreateDirectory(stagingDir);

            DotNetRuntimeManager.ExtractSpecificDirectory(downloadPath, stagingDir, NATIVE_ENTRY_PREFIX);
            DotNetRuntimeManager.ExtractSpecificDirectory
            (
                downloadPath,
                Path.Combine(stagingDir, LOCALES_DIR_NAME),
                LOCALES_ENTRY_PREFIX
            );

            VerifyExtractedFiles(stagingDir);
            var markerPath = Path.Combine(stagingDir, LOCAL_VERSION_FILE_NAME);
            await File.WriteAllTextAsync(markerPath, version, cancellationToken).ConfigureAwait(false);

            if (versionDir.Exists)
                versionDir.Delete(true);
            Directory.Move(stagingDir, versionDir.FullName);

            CleanUpOldVersions(cefRootDirectory, version);
            Log.Information("[CefRuntime] CEF 运行时更新完成: {Path}", versionDir.FullName);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[CefRuntime] CEF 运行时更新失败");
            throw;
        }
        finally
        {
            if (File.Exists(downloadPath))
                File.Delete(downloadPath);
            if (Directory.Exists(stagingDir))
            {
                try
                {
                    Directory.Delete(stagingDir, true);
                }
                catch (IOException)
                {
                    // Ignore best-effort staging cleanup errors.
                }
            }
        }
    }

    private static bool IsSafeVersionToken(string version) =>
        !version.Contains("..", StringComparison.Ordinal)
        && version.IndexOfAny(['/', '\\']) < 0
        && version.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;

    private static bool IsVersionComplete
    (
        DirectoryInfo versionDir,
        string        expectedVersion
    )
    {
        if (!versionDir.Exists)
            return false;

        var localVer = ReadLocalVersion(new FileInfo(Path.Combine(versionDir.FullName, LOCAL_VERSION_FILE_NAME)));
        if (!string.Equals(localVer, expectedVersion, StringComparison.Ordinal))
            return false;

        return HasRequiredFiles(versionDir.FullName);
    }

    private static string ReadLocalVersion(FileInfo versionFile)
    {
        try
        {
            if (versionFile.Exists)
                return File.ReadAllText(versionFile.FullName).Trim();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[CefRuntime] 无法读取本地 CEF 运行时版本");
        }

        return string.Empty;
    }

    private static bool HasRequiredFiles(string rootDir) =>
        File.Exists(Path.Combine(rootDir, "libcef.dll"))
        && File.Exists(Path.Combine(rootDir, "icudtl.dat"))
        && File.Exists(Path.Combine(rootDir, "resources.pak"))
        && Directory.Exists(Path.Combine(rootDir, LOCALES_DIR_NAME));

    private static void VerifyExtractedFiles(string rootDir)
    {
        if (!HasRequiredFiles(rootDir))
            throw new IOException($"CEF 运行时解压结果不完整: {rootDir}");
    }

    private static void CleanUpOldVersions
    (
        DirectoryInfo cefRootDirectory,
        string        currentVersion
    )
    {
        if (GameHelpers.CheckIsGameOpen() || !cefRootDirectory.Exists)
            return;

        foreach (var dir in cefRootDirectory.GetDirectories())
        {
            if (string.Equals(dir.Name, currentVersion, StringComparison.OrdinalIgnoreCase))
                continue;

            try
            {
                dir.Delete(true);
                Log.Verbose("[CefRuntime] 已清理旧版本 CEF 运行时: {Path}", dir.FullName);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Verbose(ex, "[CefRuntime] 跳过清理占用中的旧版本 CEF 目录: {Path}", dir.FullName);
            }
        }
    }

    #region Constants

    private const string PACKAGE_ID                 = "chromiumembeddedframework.runtime.win-x64";
    private const string REQUIRED_VERSION_FILE_NAME = "cef-runtime.version";
    private const string LOCAL_VERSION_FILE_NAME    = "version";
    private const string LOCALES_DIR_NAME           = "locales";
    private const string NATIVE_ENTRY_PREFIX        = "runtimes/win-x64/native/";
    private const string LOCALES_ENTRY_PREFIX       = "CEF/win-x64/locales/";

    #endregion
}
