namespace XIVLauncher.GamePatch.Models;

public sealed class GamePackageFileList
{
    public string                     BaseURL       { get; set; } = string.Empty;
    public string                     BackupBaseURL { get; set; } = string.Empty;
    public List<GamePackageFileEntry> FileList      { get; set; } = [];
}
