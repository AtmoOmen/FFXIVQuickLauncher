namespace XIVLauncher.GamePatch.Models;

public sealed class RemoteVersion
{
    public string                   BaseURL       { get; set; } = string.Empty;
    public string                   BackupBaseURL { get; set; } = string.Empty;
    public List<GameVersionArea>    Areas         { get; set; } = [];
    public List<GameVersionPackage> Packages      { get; set; } = [];
}
