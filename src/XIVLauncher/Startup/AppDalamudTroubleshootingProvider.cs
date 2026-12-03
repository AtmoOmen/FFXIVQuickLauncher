using System.IO;
using XIVLauncher.Application.Diagnostics;
using XIVLauncher.Dalamud;

namespace XIVLauncher.Startup;

internal sealed class AppDalamudTroubleshootingProvider
(
    IDiagnosticsService diagnosticsService
) : IDalamudTroubleshootingProvider
{
    public string GetTroubleshootingJSON(DirectoryInfo? gamePath) =>
        diagnosticsService.GetTroubleshootingJSONSnapshot(gamePath);
}
