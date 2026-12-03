using Microsoft.Win32;
using XIVLauncher.Core.Utilities;

namespace XIVLauncher.Core;

/// <summary>
///     启动器运行时使用的全部文件系统路径, 由组合根在启动阶段解析后注入.
/// </summary>
public sealed class AppPaths
{
    public const string APPLICATION_FOLDER_NAME = "XIVLauncherCN";

    public const string CONFIG_FILE_NAME = "launcherConfig.json";

    public const string LEGACY_CONFIG_FILE_NAME = "launcherConfigV3.json";

    public AppPaths
    (
        string        baseDirectory,
        string        roamingPath,
        DirectoryInfo patchPath
    )
    {
        BaseDirectory = baseDirectory;
        RoamingPath   = roamingPath;
        PatchPath     = patchPath;
    }

    public string BaseDirectory { get; }

    public string RoamingPath { get; }

    public string ResourcesPath =>
        Path.Join(BaseDirectory, "Resources");

    public string LogPath =>
        Path.Join(RoamingPath, "output.log");

    public string ConfigPath =>
        Path.Join(RoamingPath, CONFIG_FILE_NAME);

    public string LegacyConfigPath =>
        Path.Join(RoamingPath, LEGACY_CONFIG_FILE_NAME);

    public string AccountsDatabasePath =>
        Path.Join(RoamingPath, "accounts.db");

    public string CredentialStorePath =>
        Path.Join(RoamingPath, "cred.json");

    public string DeviceProfilePresetStorePath =>
        Path.Join(RoamingPath, "deviceProfilePresets.json");

    public string SharedDeviceProfilePath =>
        Path.Join(RoamingPath, "sharedDeviceProfile.json");

    public DirectoryInfo PatchPath { get; }

    public static AppPaths Create
    (
        string?        roamingPathOverride = null,
        DirectoryInfo? configuredPatchPath = null
    )
    {
        var roamingPath = string.IsNullOrWhiteSpace(roamingPathOverride) ?
                              Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), APPLICATION_FOLDER_NAME) :
                              Environment.ExpandEnvironmentVariables(roamingPathOverride);

        return new
        (
            AppContext.BaseDirectory,
            roamingPath,
            ResolvePatchPath(configuredPatchPath, roamingPath)
        );
    }

    public AppPaths WithPatchPath
    (
        DirectoryInfo? configuredPatchPath
    ) =>
        new(BaseDirectory, RoamingPath, ResolvePatchPath(configuredPatchPath, RoamingPath));

    public static DirectoryInfo ResolvePatchPath
    (
        DirectoryInfo? configuredPatchPath,
        string         roamingPath
    )
    {
        if (configuredPatchPath is { Exists: false })
            configuredPatchPath = null;

        return configuredPatchPath ?? new DirectoryInfo(Path.Combine(roamingPath, "patches"));
    }

    public static string ResolveExecutablePath()
    {
        var currentProcessPath = Environment.ProcessPath;
        if (IsExecutableFile(currentProcessPath))
            return currentProcessPath!;

        var launcherExecutablePath = Path.Combine(AppContext.BaseDirectory, "XIVLauncherCN.exe");
        if (IsExecutableFile(launcherExecutablePath))
            return launcherExecutablePath;

        return currentProcessPath ?? launcherExecutablePath;
    }

    /// <summary>
    ///     从注册表探测盛趣客户端安装位置, 未找到时返回默认路径.
    /// </summary>
    public static string DetectGamePath()
    {
        const string REGISTRY_PATH = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\最终幻想14";
        var          defaultPath   = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"上海数龙科技有限公司\最终幻想XIV");

        try
        {
            var foundPaths = new List<(string Path, SeVersion Version)>();

            foreach (var view in new[] { RegistryView.Registry32, RegistryView.Registry64 })
            {
                using var hklm   = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                using var subkey = hklm.OpenSubKey(REGISTRY_PATH);

                if (subkey?.GetValue("InstallLocation") is string path && Directory.Exists(path) && GameHelpers.IsValidGamePath(path))
                {
                    var versionText = Repository.Ffxiv.GetVer(new DirectoryInfo(path));
                    foundPaths.Add((path, SeVersion.Parse(versionText)));
                }
            }

            return foundPaths
                   .OrderByDescending(x => x.Version)
                   .Select(x => x.Path)
                   .FirstOrDefault() ??
                   defaultPath;
        }
        catch
        {
            return defaultPath;
        }
    }

    private static bool IsExecutableFile
    (
        string? filePath
    ) =>
        !string.IsNullOrWhiteSpace(filePath) && File.Exists(filePath) && string.Equals(Path.GetExtension(filePath), ".exe", StringComparison.OrdinalIgnoreCase);
}
