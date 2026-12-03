using System.IO.Compression;
using System.Net;
using Serilog;
using XIVLauncher.Core;
using XIVLauncher.Core.Constants;
using XIVLauncher.Core.Http;
using XIVLauncher.Core.Network;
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

    public static async Task<string> GetLatestVersionAsync
    (
        HttpClient        httpClient,
        CancellationToken cancellationToken = default
    )
    {
        using var runtimeResponse = await httpClient.GetAsync(Links.DALAMUD_RUNTIME_INFO_URL, cancellationToken).ConfigureAwait(false);
        await runtimeResponse.EnsureSuccessWithDiagnosticsAsync(cancellationToken).ConfigureAwait(false);
        var runtimeVersion = await runtimeResponse.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        return runtimeVersion.Trim();
    }

    public static async Task<string> GetLatestVersionAsync
    (
        CancellationToken cancellationToken = default
    )
    {
        using var httpClient = XLHttpClientFactory.Create(TimeSpan.FromSeconds(10), 50, DecompressionMethods.All);
        httpClient.Timeout = TimeSpan.FromSeconds(15);
        httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("XIVLauncherCN");
        return await GetLatestVersionAsync(httpClient, cancellationToken).ConfigureAwait(false);
    }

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

        if (!runtimeDirectory.Exists)
            Directory.CreateDirectory(runtimeDirectory.FullName);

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

        try
        {
            var packageBaseAddress = await GetPackageBaseAddressAsync(cancellationToken).ConfigureAwait(false);
            var dotnetURL =
                $"{packageBaseAddress}/microsoft.netcore.app.runtime.{runtimeIdentifier}/{version}/microsoft.netcore.app.runtime.{runtimeIdentifier}.{version}.nupkg";
            var desktopURL =
                $"{packageBaseAddress}/microsoft.windowsdesktop.app.runtime.{runtimeIdentifier}/{version}/microsoft.windowsdesktop.app.runtime.{runtimeIdentifier}.{version}.nupkg";
            var dotnetVersion = version.Split('.')[0];

            Log.Information("[Runtime] 正在下载 .NET 运行时 {RuntimeIdentifier} v{Version}", runtimeIdentifier, version);
            using var downloader = new HttpClientDownloadWithProgress([(dotnetURL, downloadPath), (desktopURL, desktopDownloadPath)]);
            if (reportProgress != null)
                downloader.ProgressChanged += (size, downloaded, progress) => reportProgress(size, downloaded, progress);
            await downloader.Download(cancellationToken).ConfigureAwait(false);
            if (runtimeDirectory.Exists)
                runtimeDirectory.Delete(true);
            runtimeDirectory.Create();
            ExtractSpecificDirectory
                (downloadPath, Path.Combine(runtimeDirectory.FullName, "shared", "Microsoft.NETCore.App", version), $"runtimes/{runtimeIdentifier}/native/");
            ExtractSpecificDirectory
            (
                downloadPath,
                Path.Combine(runtimeDirectory.FullName, "shared", "Microsoft.NETCore.App", version),
                $"runtimes/{runtimeIdentifier}/lib/net{dotnetVersion}.0/"
            );

            Log.Information("[Runtime] 正在下载 .NET 桌面运行时 {RuntimeIdentifier} v{Version}", runtimeIdentifier, version);
            ExtractSpecificDirectory
            (
                desktopDownloadPath,
                Path.Combine(runtimeDirectory.FullName, "shared", "Microsoft.WindowsDesktop.App", version),
                $"runtimes/{runtimeIdentifier}/native/"
            );
            ExtractSpecificDirectory
            (
                desktopDownloadPath,
                Path.Combine(runtimeDirectory.FullName, "shared", "Microsoft.WindowsDesktop.App", version),
                $"runtimes/{runtimeIdentifier}/lib/net{dotnetVersion}.0/"
            );

            Directory.CreateDirectory(Path.Combine(runtimeDirectory.FullName, "host", "fxr", version));
            File.Move
            (
                Path.Combine(runtimeDirectory.FullName, "shared", "Microsoft.NETCore.App", version, "hostfxr.dll"),
                Path.Combine(runtimeDirectory.FullName, "host",   "fxr",                   version, "hostfxr.dll"),
                true
            );

            await File.WriteAllTextAsync(versionFile.FullName, version, cancellationToken);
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
                return File.ReadAllText(versionFile.FullName);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[Runtime] 无法读取本地运行时版本");
        }

        return string.Empty;
    }

    private static void ExtractSpecificDirectory
    (
        string zipPath,
        string extractPath,
        string directoryToExtract
    )
    {
        using var archive = ZipFile.OpenRead(zipPath);

        foreach (var entry in archive.Entries)
        {
            if (!entry.FullName.StartsWith(directoryToExtract, StringComparison.OrdinalIgnoreCase))
                continue;

            var destinationPath      = Path.Combine(extractPath, entry.FullName[directoryToExtract.Length..]);
            var destinationDirectory = Path.GetDirectoryName(destinationPath);

            if (!string.IsNullOrEmpty(destinationDirectory))
                Directory.CreateDirectory(destinationDirectory);

            if (!string.IsNullOrEmpty(entry.Name))
                entry.ExtractToFile(destinationPath, true);
        }
    }

    private static async Task<string> GetPackageBaseAddressAsync
    (
        CancellationToken cancellationToken
    )
    {
        var networkEnvironment = await NetworkEnvironmentService.Shared.GetCurrentAsync(cancellationToken).ConfigureAwait(false);
        var packageBaseAddress = networkEnvironment.Region == NetworkRegion.NotChineseMainland ?
                                     Links.NUGET_V3_FLAT_CONTAINER_URL :
                                     Links.HUAWEI_NUGET_V3_REMOTE_URL;

        Log.Information
        (
            "[Runtime] 网络区域 {Region}, 使用 NuGet 源 {PackageBaseAddress}",
            networkEnvironment.Region,
            packageBaseAddress
        );
        return packageBaseAddress;
    }

    #region Constants

    private const string WIN_X64_RUNTIME_IDENTIFIER = "win-x64";

    #endregion
}
