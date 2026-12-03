using System.Text.Json.Serialization;

namespace XIVLauncher.Accounts.DeviceProfiles;

public sealed class DeviceProfilePreset
{
    [JsonPropertyName("Id")]
    public string ID { get; init; } = string.Empty;

    public string Remark { get; init; } = string.Empty;

    [JsonPropertyName("DeviceId")]
    public string DeviceID { get; init; } = string.Empty;

    public string MacAddress { get; init; } = string.Empty;

    public string HostName { get; init; } = string.Empty;

    [JsonPropertyName("GeneratedUtcTicks")]
    public long GeneratedUTCTicks { get; init; }

    public string DisplayName =>
        string.IsNullOrWhiteSpace(Remark) ?
            $"{HostName} / {MacAddress} / {GetShortDeviceID()}" :
            Remark;

    public bool Matches(DeviceProfileSnapshot snapshot) =>
        ToSnapshot().Equals(snapshot);

    public DeviceProfileSnapshot ToSnapshot() =>
        new()
        {
            DeviceID   = DeviceID,
            MacAddress = MacAddress,
            HostName   = HostName
        };

    public DeviceProfilePreset WithGeneratedUTCTicks(long generatedUTCTicks, string? remark = null) =>
        new()
        {
            ID                = ID,
            Remark            = remark?.Trim() ?? Remark,
            DeviceID          = DeviceID,
            MacAddress        = MacAddress,
            HostName          = HostName,
            GeneratedUTCTicks = generatedUTCTicks
        };

    private string GetShortDeviceID()
    {
        if (string.IsNullOrWhiteSpace(DeviceID))
            return "未命名";

        return DeviceID.Length <= 8 ?
                   DeviceID :
                   DeviceID[..8];
    }
}
