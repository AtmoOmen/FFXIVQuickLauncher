using XIVLauncher.Core;
using XIVLauncher.Dalamud;

namespace XIVLauncher.Application.Diagnostics;

internal sealed class TroubleshootingPayload
{
    public required DateTime When { get; set; }

    public required bool DalamudEnabled { get; set; }

    public required DalamudLoadMethod DalamudLoadMethod { get; set; }

    public required decimal DalamudInjectionDelay { get; set; }

    public required bool EncryptArguments { get; set; }

    public required string LauncherVersion { get; set; }

    public required string LauncherHash { get; set; }

    public required bool Official { get; set; }

    public required DPIAwareness DpiAwareness { get; set; }

    public required string ObservedGameVersion { get; set; }

    public required string ObservedEx1Version { get; set; }

    public required string ObservedEx2Version { get; set; }

    public required string ObservedEx3Version { get; set; }

    public required string ObservedEx4Version { get; set; }

    public required string ObservedEx5Version { get; set; }

    public required bool BckMatch { get; set; }

    public required IndexIntegrityResult IndexIntegrity { get; set; }
}
