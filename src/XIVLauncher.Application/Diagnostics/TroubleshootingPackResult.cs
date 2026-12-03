namespace XIVLauncher.Application.Diagnostics;

public sealed record TroubleshootingPackResult
(
    string                PackFullName,
    long                  FileSizeBytes,
    IReadOnlyList<string> CollectedLogs,
    IReadOnlyList<string> SkippedLogs
);
