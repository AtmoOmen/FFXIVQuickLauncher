using Serilog;
using XIVLauncher.Core;
using XIVLauncher.Core.Utilities;

namespace XIVLauncher.Game.Runtime;

public static class DotNetRuntimeManager
{
    public static DirectoryInfo GetRuntimeDirectory
    (
        AppPaths paths,
        string   runtimeIdentifier
    ) =>
        string.Equals(runtimeIdentifier, WIN_X64_RUNTIME_IDENTIFIER, StringComparison.OrdinalIgnoreCase) ?
            new(Path.Combine(paths.RoamingPath, "runtime")) :
            new(Path.Combine(paths.RoamingPath, $"runtime-{runtimeIdentifier}"));

    public static async Task EnsureRuntimeAsync
    (
        DirectoryInfo                 runtimeDirectory,
        string                        version,
        string                        runtimeIdentifier,
        string                        displayName,
        Action<string>?               setLoadingMessage = null,
        Action<long?, long, double?>? reportProgress    = null,
        CancellationToken             cancellationToken = default
    )
    {
        Log.Information("[Runtime] 开始检查 {DisplayName} {Version} 完整性", displayName, version);

        var versionFile        = new FileInfo(Path.Combine(runtimeDirectory.FullName, "version"));
        var localVersion       = GetLocalRuntimeVersion(versionFile);
        var runtimeNeedsUpdate = localVersion != version;
        var runtimePaths       = GetRequiredPaths(runtimeDirectory, version);

        if (runtimePaths.All(path => path.Exists) && !runtimeNeedsUpdate)
        {
            Log.Information("[Runtime] {DisplayName} 已是最新版本: {Version}", displayName, version);
            return;
        }

        Log.Information("[Runtime] 需要更新 {DisplayName}: 本地={LocalVersion}, 目标={RemoteVersion}", displayName, localVersion, version);
        setLoadingMessage?.Invoke("正在更新依赖库...");

        var downloadPath        = PlatformHelpers.GetTempFileName();
        var desktopDownloadPath = PlatformHelpers.GetTempFileName();
        var stagingDir          = $"{runtimeDirectory.FullName.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)}.tmp";

        try
        {
            var packageBaseAddress = await NuGetRuntimePackage.GetPackageBaseAddressAsync(cancellationToken).ConfigureAwait(false);
            var dotnetURL          = NuGetRuntimePackage.BuildPackageURL(packageBaseAddress, $"microsoft.netcore.app.runtime.{runtimeIdentifier}",        version);
            var desktopURL         = NuGetRuntimePackage.BuildPackageURL(packageBaseAddress, $"microsoft.windowsdesktop.app.runtime.{runtimeIdentifier}", version);
            var dotnetVersion      = version.Split('.')[0];

            Log.Information("[Runtime] 正在下载 .NET 运行时 {RuntimeIdentifier} v{Version}", runtimeIdentifier, version);

            using var downloader = new HTTPClientDownloadWithProgress
                ([new DownloadItem(dotnetURL, downloadPath), new DownloadItem(desktopURL, desktopDownloadPath)]);
            if (reportProgress != null)
                downloader.ProgressChanged += (size, downloaded, progress) => reportProgress(size, downloaded, progress);

            await downloader.Download(cancellationToken).ConfigureAwait(false);

            setLoadingMessage?.Invoke("正在解压依赖库...");
            reportProgress?.Invoke(null, 0, null);

            NuGetRuntimePackage.TryDeleteDirectory(stagingDir);
            Directory.CreateDirectory(stagingDir);

            var netCoreTargetDir = Path.Combine(stagingDir, "shared", "Microsoft.NETCore.App",        version);
            var desktopTargetDir = Path.Combine(stagingDir, "shared", "Microsoft.WindowsDesktop.App", version);

            NuGetRuntimePackage.ExtractEntries
            (
                downloadPath,
                [
                    new($"runtimes/{runtimeIdentifier}/native/", netCoreTargetDir),
                    new($"runtimes/{runtimeIdentifier}/lib/net{dotnetVersion}.0/", netCoreTargetDir)
                ],
                cancellationToken
            );

            NuGetRuntimePackage.ExtractEntries
            (
                desktopDownloadPath,
                [
                    new($"runtimes/{runtimeIdentifier}/native/", desktopTargetDir),
                    new($"runtimes/{runtimeIdentifier}/lib/net{dotnetVersion}.0/", desktopTargetDir)
                ],
                cancellationToken
            );

            Directory.CreateDirectory(Path.Combine(stagingDir, "host", "fxr", version));
            File.Move
            (
                Path.Combine(netCoreTargetDir, "hostfxr.dll"),
                Path.Combine(stagingDir,       "host", "fxr", version, "hostfxr.dll"),
                true
            );

            await File.WriteAllTextAsync(Path.Combine(stagingDir, "version"), version, cancellationToken).ConfigureAwait(false);

            if (runtimeDirectory.Parent is { Exists: false } parentDir)
                parentDir.Create();

            NuGetRuntimePackage.ReplaceDirectory(stagingDir, runtimeDirectory);
            Log.Information("[Runtime] {DisplayName} 更新完成", displayName);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[Runtime] {DisplayName} 更新失败", displayName);
            throw;
        }
        finally
        {
            if (File.Exists(downloadPath))
                File.Delete(downloadPath);

            if (File.Exists(desktopDownloadPath))
                File.Delete(desktopDownloadPath);

            NuGetRuntimePackage.TryDeleteDirectory(stagingDir);
        }
    }

    private static DirectoryInfo[] GetRequiredPaths
    (
        DirectoryInfo runtimeDirectory,
        string        version
    ) =>
    [
        new(Path.Combine(runtimeDirectory.FullName, "host",   "fxr",                          version)),
        new(Path.Combine(runtimeDirectory.FullName, "shared", "Microsoft.NETCore.App",        version)),
        new(Path.Combine(runtimeDirectory.FullName, "shared", "Microsoft.WindowsDesktop.App", version))
    ];

    private static string GetLocalRuntimeVersion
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
            Log.Error(ex, "[Runtime] 无法读取本地运行时版本");
        }

        return string.Empty;
    }

    #region Constants

    private const string WIN_X64_RUNTIME_IDENTIFIER = "win-x64";

    #endregion
}
