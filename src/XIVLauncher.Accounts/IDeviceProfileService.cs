using XIVLauncher.Accounts.DeviceProfiles;

namespace XIVLauncher.Accounts;

/// <summary>
///     设备预设的存储、解析、轮换与账号绑定.
/// </summary>
public interface IDeviceProfileService
{
    IReadOnlyList<DeviceProfilePreset> GetPresets();

    DeviceProfilePreset? FindPreset(string? presetId);

    DeviceProfilePreset GetSharedPreset();

    ResolvedDeviceProfile Resolve(XIVAccount? account, bool persistChanges);

    void UpdateSettings(XIVAccount account, bool dynamicEnabled, bool isDeviceProfileRotation, int rotationDays);

    DeviceProfilePreset SaveSelection(XIVAccount account, DeviceProfileSnapshot snapshot, long generatedUtcTicks, string? remark);

    DeviceProfilePreset ApplySelection(XIVAccount account, DeviceProfileSnapshot snapshot, long generatedUtcTicks, string? remark);

    DeviceProfilePreset SaveSelection(XIVAccount account, DeviceProfilePreset preset);

    DeviceProfilePreset SaveSharedSelection(DeviceProfileSnapshot snapshot, long generatedUtcTicks, string? remark);

    DeviceProfilePreset SaveSharedSelection(DeviceProfilePreset preset);

    DeviceProfilePreset CreatePreset(DeviceProfileSnapshot snapshot, long generatedUtcTicks, string? remark);

    DeviceProfilePreset DeletePreset(string presetId, IReadOnlyList<XIVAccount> accounts);

    void CleanupUnusedPreset(string presetId, IReadOnlyList<XIVAccount> accounts);

    void MigrateLegacyProfiles(IReadOnlyList<XIVAccount> accounts);
}
