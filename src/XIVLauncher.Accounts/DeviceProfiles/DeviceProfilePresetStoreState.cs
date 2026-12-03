using System.Text.Json.Serialization;

namespace XIVLauncher.Accounts.DeviceProfiles;

public sealed class DeviceProfilePresetStoreState
{
    public int Version { get; init; } = 1;

    [JsonPropertyName("SharedPresetId")]
    public string SharedPresetID { get; init; } = string.Empty;

    public IReadOnlyList<DeviceProfilePreset> Presets { get; init; } = [];
}
