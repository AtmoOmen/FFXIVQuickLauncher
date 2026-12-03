using System.IO;
using XIVLauncher.Application.Diagnostics;
using XIVLauncher.Dalamud;

namespace XIVLauncher.Startup;

internal sealed class AppDalamudTroubleshootingProvider
(
    IDiagnosticsService diagnosticsService
) : IDalamudTroubleshootingProvider
{
    public string GetTroubleshootingJson(DirectoryInfo? gamePath) =>
        diagnosticsService.GetTroubleshootingJsonSnapshot(gamePath);
}
