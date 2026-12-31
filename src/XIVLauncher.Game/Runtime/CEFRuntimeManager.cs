using Serilog;
using XIVLauncher.Core.Utilities;

namespace XIVLauncher.Game.Runtime;

public static class CEFRuntimeManager
{
    public static string? ReadRequiredVersion
    (
        DirectoryInfo dalamudVersionDirectory
    )
    {
        var versionFile = new FileInfo(Path.Combine(dalamudVersionDirectory.FullName, CEFHOST_DIR_NAME, REQUIRED_VERSION_FILE_NAME));
        if (!versionFile.Exists)
            return null;

        var raw = File.ReadAllText(versionFile.FullName).Trim();

        if (string.IsNullOrWhiteSpace(raw) || !IsSafeVersionToken(raw))
        {
            Log.Warning("[CEFRuntime] 无效的 CEF 运行时版本声明: {Version}", raw);
            return null;
        }

        return raw;
    }

    public static async Task<DirectoryInfo> EnsureRuntimeAsync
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

        Log.Information("[CEFRuntime] 开始检查 CEF 运行时 {Version} 完整性", version);

        if (!cefRootDirectory.Exists)
            cefRootDirectory.Create();

        var versionDir = new DirectoryInfo(Path.Combine(cefRootDirectory.FullName, version));

        if (IsVersionComplete(versionDir, version))
        {
            Log.Information("[CEFRuntime] CEF 运行时已是最新版本: {Version}", version);
            CleanUpOldVersions(cefRootDirectory, version);
            return versionDir;
        }

        if (versionDir.Exists && GameHelpers.CheckIsGameOpen())
            throw new IOException($"游戏正在运行，无法覆盖修复占用中的 CEF 运行时目录: {versionDir.FullName}");

        Log.Information("[CEFRuntime] 需要更新 CEF 运行时: 目标={Version}", version);
        setLoadingMessage?.Invoke("正在更新 WebView 运行时...");

        var downloadPath = PlatformHelpers.GetTempFileName();
        var stagingDir   = Path.Combine(cefRootDirectory.FullName, $"{version}.tmp");

        try
        {
            var packageBaseAddress = await NuGetRuntimePackage.GetPackageBaseAddressAsync(cancellationToken).ConfigureAwait(false);
            var nupkgURL           = NuGetRuntimePackage.BuildPackageURL(packageBaseAddress, PACKAGE_ID, version);

            Log.Information("[CEFRuntime] 正在下载 CEF 运行时 {PackageId} v{Version}", PACKAGE_ID, version);

            using var downloader = new HTTPClientDownloadWithProgress([new DownloadItem(nupkgURL, downloadPath)]);
            if (reportProgress != null)
                downloader.ProgressChanged += (size, downloaded, progress) => reportProgress(size, downloaded, progress);

            await downloader.Download(cancellationToken).ConfigureAwait(false);

            setLoadingMessage?.Invoke("正在解压 WebView 运行时...");
            reportProgress?.Invoke(null, 0, null);

            NuGetRuntimePackage.TryDeleteDirectory(stagingDir);
            Directory.CreateDirectory(stagingDir);

            NuGetRuntimePackage.ExtractEntries
            (
                downloadPath,
                [
                    new(NATIVE_ENTRY_PREFIX, stagingDir),
                    new(LOCALES_ENTRY_PREFIX, Path.Combine(stagingDir, LOCALES_DIR_NAME))
                ],
                cancellationToken
            );

            var missingFiles = GetMissingRequiredFiles(stagingDir);
            if (missingFiles.Count > 0)
                throw new IOException($"CEF 运行时解压结果不完整 ({stagingDir})，缺少文件: {string.Join(", ", missingFiles)}");

            var markerPath = Path.Combine(stagingDir, LOCAL_VERSION_FILE_NAME);
            await File.WriteAllTextAsync(markerPath, version, cancellationToken).ConfigureAwait(false);

            NuGetRuntimePackage.ReplaceDirectory(stagingDir, versionDir);
            CleanUpOldVersions(cefRootDirectory, version);
            Log.Information("[CEFRuntime] CEF 运行时更新完成: {Path}", versionDir.FullName);

            return versionDir;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[CEFRuntime] CEF 运行时更新失败");
            throw;
        }
        finally
        {
            if (File.Exists(downloadPath))
                File.Delete(downloadPath);

            NuGetRuntimePackage.TryDeleteDirectory(stagingDir);
        }
    }

    private static bool IsSafeVersionToken
    (
        string version
    ) =>
        !version.Contains("..", StringComparison.Ordinal) && version.IndexOfAny(['/', '\\']) < 0 && version.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;

    private static bool IsVersionComplete
    (
        DirectoryInfo versionDir,
        string        expectedVersion
    )
    {
        if (!versionDir.Exists)
            return false;

        var localVer = ReadLocalVersion(new FileInfo(Path.Combine(versionDir.FullName, LOCAL_VERSION_FILE_NAME)));
        return string.Equals(localVer, expectedVersion, StringComparison.Ordinal) && GetMissingRequiredFiles(versionDir.FullName).Count == 0;
    }

    private static string ReadLocalVersion
    (
        FileInfo versionFile
    )
    {
        try
        {
            if (versionFile.Exists)
                return File.ReadAllText(versionFile.FullName).Trim();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[CEFRuntime] 无法读取本地 CEF 运行时版本");
        }

        return string.Empty;
    }

    private static List<string> GetMissingRequiredFiles
    (
        string rootDir
    )
    {
        var missingFiles = new List<string>();

        foreach (var relativePath in RequiredFiles)
        {
            if (!File.Exists(Path.Combine(rootDir, relativePath)))
                missingFiles.Add(relativePath);
        }

        return missingFiles;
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
                Log.Verbose("[CEFRuntime] 已清理旧版本 CEF 运行时: {Path}", dir.FullName);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Verbose(ex, "[CEFRuntime] 跳过清理占用中的旧版本 CEF 目录: {Path}", dir.FullName);
            }
        }
    }

    #region Constants

    private const string PACKAGE_ID                 = "chromiumembeddedframework.runtime.win-x64";
    private const string CEFHOST_DIR_NAME           = "cefhost";
    private const string REQUIRED_VERSION_FILE_NAME = "cef-runtime.version";
    private const string LOCAL_VERSION_FILE_NAME    = "version";
    private const string LOCALES_DIR_NAME           = "locales";
    private const string NATIVE_ENTRY_PREFIX        = "runtimes/win-x64/native/";
    private const string LOCALES_ENTRY_PREFIX       = "CEF/win-x64/locales/";

    private static readonly string[] RequiredFiles =
    [
        "libcef.dll",
        "chrome_elf.dll",
        "icudtl.dat",
        "v8_context_snapshot.bin",
        "resources.pak",
        "chrome_100_percent.pak",
        Path.Combine(LOCALES_DIR_NAME, "en-US.pak"),
        Path.Combine(LOCALES_DIR_NAME, "zh-CN.pak")
    ];

    #endregion
}
