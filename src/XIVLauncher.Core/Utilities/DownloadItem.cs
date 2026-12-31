namespace XIVLauncher.Core.Utilities;

public readonly record struct DownloadItem
(
    string URL,
    string Path,
    long?  ExpectedSize = null
);
