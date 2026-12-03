using System.Text.Json.Serialization;

namespace XIVLauncher.Accounts.DeviceProfiles;

public sealed class DeviceProfileSnapshot : IEquatable<DeviceProfileSnapshot>
{
    [JsonPropertyName("DeviceId")]
    public required string DeviceID { get; init; }

    public required string MacAddress { get; init; }

    public required string HostName { get; init; }

    public string MacHash => FakeMachineInfo.GetMacHash(MacAddress);

    public string CasCid => FakeMachineInfo.GetCasCid(MacAddress);

    public bool Equals(DeviceProfileSnapshot? other) =>
        other is not null                                                     &&
        string.Equals(DeviceID,   other.DeviceID,   StringComparison.Ordinal) &&
        string.Equals(MacAddress, other.MacAddress, StringComparison.Ordinal) &&
        string.Equals(HostName,   other.HostName,   StringComparison.Ordinal);

    public override bool Equals(object? obj) =>
        obj is DeviceProfileSnapshot other && Equals(other);

    public override int GetHashCode() =>
        HashCode.Combine(DeviceID, MacAddress, HostName);
}
