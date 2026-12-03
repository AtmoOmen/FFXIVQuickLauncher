namespace XIVLauncher.Dalamud;

public interface IDalamudTroubleshootingProvider
{
    string GetTroubleshootingJSON(DirectoryInfo? gamePath);
}
