namespace XIVLauncher.Application.Diagnostics;

public interface IDiagnosticsService
{
    void LogException(Exception exception, string context);

    string GetTroubleshootingJSONSnapshot(DirectoryInfo? gamePath);

    Task<string> GetTroubleshootingJSONAsync(DirectoryInfo? gamePath, CancellationToken cancellationToken = default);

    Task LogTroubleshootingAsync(DirectoryInfo? gamePath, CancellationToken cancellationToken = default);

    Task<TroubleshootingPackResult> CreatePackAsync(CancellationToken cancellationToken = default);

    string BuildEnvironmentSummary(string context);
}
