namespace XIVLauncher.Application.Diagnostics;

public interface IDiagnosticsService
{
    void LogException(Exception exception, string context);

    string GetTroubleshootingJsonSnapshot(DirectoryInfo? gamePath);

    Task<string> GetTroubleshootingJsonAsync(DirectoryInfo? gamePath, CancellationToken cancellationToken = default);

    Task LogTroubleshootingAsync(DirectoryInfo? gamePath, CancellationToken cancellationToken = default);

    Task<TroubleshootingPackResult> CreatePackAsync(CancellationToken cancellationToken = default);
}
