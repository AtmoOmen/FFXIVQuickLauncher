namespace XIVLauncher.Application.Diagnostics;

public sealed record LauncherBuildInfo
(
    string Version,
    string GitHash,
    string BuildOrigin,
    bool   IsOfficial
);
