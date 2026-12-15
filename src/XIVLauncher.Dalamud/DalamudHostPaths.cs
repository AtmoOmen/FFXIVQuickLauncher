namespace XIVLauncher.Dalamud;

public sealed record DalamudHostPaths
(
    DirectoryInfo AddonDirectory,
    DirectoryInfo RuntimeDirectory,
    DirectoryInfo CEFRuntimeDirectory,
    DirectoryInfo AssetDirectory,
    DirectoryInfo ConfigDirectory,
    DirectoryInfo LogDirectory,
    DirectoryInfo LauncherDirectory
);
