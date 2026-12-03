namespace XIVLauncher.GamePatch.Integrity.Models;

public sealed class IntegrityCheckResult
{
    public Dictionary<string, string> Hashes          { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, ulong>  Sizes           { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public string                     GameVersion     { get; set; } = string.Empty;
    public string                     LastGameVersion { get; set; } = string.Empty;
    public string                     BaseURL         { get; set; } = string.Empty;
    public string                     DataVersion     { get; set; } = string.Empty;
    public string                     AppID           { get; set; } = string.Empty;
}
