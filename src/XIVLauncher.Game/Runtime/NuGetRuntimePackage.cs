using System.IO.Compression;
using Serilog;
using XIVLauncher.Core.Constants;
using XIVLauncher.Core.Network;

namespace XIVLauncher.Game.Runtime;

internal static class NuGetRuntimePackage
{
    public readonly record struct ExtractMapping
    (
        string EntryPrefix,
        string TargetDirectory
    );

    public static async Task<string> GetPackageBaseAddressAsync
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

    public static string BuildPackageURL
    (
        string packageBaseAddress,
        string packageID,
        string version
    )
    {
        var normalizedID      = packageID.ToLowerInvariant();
        var normalizedVersion = version.ToLowerInvariant();

        return $"{packageBaseAddress}/{normalizedID}/{normalizedVersion}/{normalizedID}.{normalizedVersion}.nupkg";
    }

    public static void ExtractEntries
    (
        string                        zipPath,
        IReadOnlyList<ExtractMapping> mappings,
        CancellationToken             cancellationToken = default
    )
    {
        var normalizedMappings = new (string Prefix, string TargetFullPath)[mappings.Count];

        for (var i = 0; i < mappings.Count; i++)
        {
            var fullTarget = Path.GetFullPath(mappings[i].TargetDirectory);
            if (!fullTarget.EndsWith(Path.DirectorySeparatorChar))
                fullTarget += Path.DirectorySeparatorChar;

            normalizedMappings[i] = (mappings[i].EntryPrefix, fullTarget);
        }

        using var archive = ZipFile.OpenRead(zipPath);

        foreach (var entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (string.IsNullOrEmpty(entry.Name))
                continue;

            foreach (var (prefix, targetFullPath) in normalizedMappings)
            {
                if (!entry.FullName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    continue;

                var relativePath    = entry.FullName[prefix.Length..];
                var destinationPath = Path.GetFullPath(Path.Combine(targetFullPath, relativePath));

                if (!destinationPath.StartsWith(targetFullPath, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"压缩包条目路径越界: {entry.FullName}");

                var destinationDirectory = Path.GetDirectoryName(destinationPath);
                if (!string.IsNullOrEmpty(destinationDirectory))
                    Directory.CreateDirectory(destinationDirectory);

                entry.ExtractToFile(destinationPath, true);
                break;
            }
        }
    }

    public static void ReplaceDirectory
    (
        string        stagingDirectory,
        DirectoryInfo targetDirectory
    )
    {
        if (targetDirectory.Exists)
            targetDirectory.Delete(true);

        Directory.Move(stagingDirectory, targetDirectory.FullName);
    }

    public static void TryDeleteDirectory
    (
        string directoryPath
    )
    {
        if (!Directory.Exists(directoryPath))
            return;

        try
        {
            Directory.Delete(directoryPath, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // ignored
        }
    }
}
