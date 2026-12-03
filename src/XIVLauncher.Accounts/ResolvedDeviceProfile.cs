using XIVLauncher.Accounts.DeviceProfiles;

namespace XIVLauncher.Accounts;

public sealed record ResolvedDeviceProfile
(
    DeviceProfileSnapshot Snapshot,
    string?               PresetID,
    bool                  DynamicEnabled,
    bool                  IsRotationEnabled,
    int                   RotationDays,
    long                  LastGeneratedUTCTicks
);
