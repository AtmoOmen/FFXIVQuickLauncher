using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using XIVLauncher.Accounts;
using XIVLauncher.Accounts.DeviceProfiles;

namespace XIVLauncher.Windows.ViewModel;

internal sealed partial class AccountDeviceProfileWindowViewModel : ObservableObject
{
    [GeneratedRegex("^[0-9A-F]{32}:[0-9A-F]{32}:[0-9A-F]{32}$")]
    private static partial Regex DeviceIDPattern();

    private readonly IAccountService       accountService;
    private readonly IDeviceProfileService deviceProfileService;

    private XIVAccount?            account;
    private DeviceProfilePreset?   savedIndependentPreset;
    private DeviceProfileSnapshot? selectedPresetSnapshot;
    private bool                   isApplyingPresetSelection;
    private bool                   isApplyingSnapshot;
    private bool                   snapshotTouched;
    private bool                   persistChanges;

    public AccountDeviceProfileWindowViewModel
    (
        IAccountService       accountService,
        IDeviceProfileService deviceProfileService,
        XIVAccount?           targetAccount,
        bool                  persistChanges = true
    )
    {
        this.accountService       = accountService;
        this.deviceProfileService = deviceProfileService;

        if (targetAccount == null)
            LoadShared();
        else
            Load(targetAccount, persistChanges);
    }

    public ObservableCollection<DeviceProfilePreset> Presets { get; } = [];

    public string MacHash =>
        TryNormalizeMacAddress(MacAddress, out var normalizedValue, out _) ?
            FakeMachineInfo.GetMacHash(normalizedValue) :
            string.Empty;

    public string CasCid =>
        TryNormalizeMacAddress(MacAddress, out var normalizedValue, out _) ?
            FakeMachineInfo.GetCasCid(normalizedValue) :
            string.Empty;

    public bool IsSharedMode { get; private set; }

    public bool IsAccountMode => !IsSharedMode;

    public string WindowTitle =>
        IsSharedMode ?
            "共享设备信息设置" :
            "账号设备信息设置";

    public string ProfileKindText =>
        IsSharedMode ?
            "共享设备信息" :
            "账号设备信息";

    public string DescriptionText =>
        IsSharedMode ?
            "配置所有账号共用的设备信息" :
            "配置该账号独立使用的设备信息";

    public Visibility AccountModeOptionsVisibility =>
        IsSharedMode ?
            Visibility.Collapsed :
            Visibility.Visible;

    public Visibility AccountModeSectionVisibility =>
        IsSharedMode ?
            Visibility.Collapsed :
            Visibility.Visible;

    public bool CanEditRotationDays => DynamicEnabled && PeriodicRefreshEnabled;

    public bool CanEditDeviceDetails => IsSharedMode || DynamicEnabled;

    public bool CanSelectPreset => IsSharedMode || DynamicEnabled;

    public long GeneratedUTCTicks { get; private set; }

    [ObservableProperty]
    public partial string AccountDisplayName { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string PresetRemark { get; set; } = string.Empty;

    public string SelectedPresetID
    {
        get;
        set
        {
            var normalizedValue = value ?? string.Empty;
            if (!SetProperty(ref field, normalizedValue))
                return;

            if (isApplyingPresetSelection)
                return;

            ApplySelectedPreset(normalizedValue);
        }
    } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEditRotationDays))]
    [NotifyPropertyChangedFor(nameof(CanEditDeviceDetails))]
    [NotifyPropertyChangedFor(nameof(CanSelectPreset))]
    public partial bool DynamicEnabled { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEditRotationDays))]
    public partial bool PeriodicRefreshEnabled { get; set; }

    public int RotationDays
    {
        get;
        set => SetProperty(ref field, AccountService.NormalizeDeviceProfileRotationDays(value));
    } = AccountService.DEFAULT_DEVICE_PROFILE_ROTATION_DAYS;

    [ObservableProperty]
    public partial string DeviceID { get; set; } = string.Empty;

    partial void OnDeviceIDChanged(string value) =>
        OnSnapshotFieldsChanged();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MacHash))]
    [NotifyPropertyChangedFor(nameof(CasCid))]
    public partial string MacAddress { get; set; } = string.Empty;

    partial void OnMacAddressChanged(string value) =>
        OnSnapshotFieldsChanged();

    [ObservableProperty]
    public partial string HostName { get; set; } = string.Empty;

    partial void OnHostNameChanged(string value) =>
        OnSnapshotFieldsChanged();

    public void Load
    (
        XIVAccount targetAccount,
        bool       persistChanges
    )
    {
        account = persistChanges ?
                      accountService.Accounts.First(existing => existing.ID == targetAccount.ID) :
                      targetAccount;
        this.persistChanges = persistChanges;

        ApplyMode(false);
        LoadPresets();

        var sharedPreset = GetRequiredSharedPreset();
        savedIndependentPreset = deviceProfileService.FindPreset(account.DeviceProfilePresetID);

        var currentPreset = account.DeviceProfileDynamicEnabled ?
                                savedIndependentPreset ?? sharedPreset :
                                sharedPreset;

        GeneratedUTCTicks = account.DeviceProfileDynamicEnabled ?
                                account.DeviceProfileLastGeneratedUTCTicks > 0 ?
                                    account.DeviceProfileLastGeneratedUTCTicks :
                                    currentPreset.GeneratedUTCTicks :
                                sharedPreset.GeneratedUTCTicks;
        snapshotTouched = false;

        AccountDisplayName     = account.DisplayName;
        DynamicEnabled         = account.DeviceProfileDynamicEnabled;
        PeriodicRefreshEnabled = account.IsDeviceProfileRotation;
        RotationDays           = AccountService.NormalizeDeviceProfileRotationDays(account.DeviceProfileRotationDays);

        ApplyPreset(currentPreset);
    }

    public void LoadShared()
    {
        account        = null;
        persistChanges = true;

        ApplyMode(true);
        LoadPresets();

        var sharedPreset = GetRequiredSharedPreset();

        savedIndependentPreset = null;
        GeneratedUTCTicks      = sharedPreset.GeneratedUTCTicks;
        snapshotTouched        = false;
        AccountDisplayName     = "共享设备信息";
        DynamicEnabled         = false;
        PeriodicRefreshEnabled = false;
        RotationDays           = AccountService.DEFAULT_DEVICE_PROFILE_ROTATION_DAYS;

        ApplyPreset(sharedPreset);
    }

    public void Save()
    {
        var snapshot = CreateValidatedSnapshot();
        if (!snapshotTouched && HasSnapshotChanged(snapshot))
            GeneratedUTCTicks = DateTimeOffset.UtcNow.UtcTicks;

        if (IsSharedMode)
        {
            var sharedPreset = deviceProfileService.SaveSharedSelection(snapshot, GeneratedUTCTicks, PresetRemark);
            LoadPresets();
            ApplyPreset(sharedPreset);
            GeneratedUTCTicks = sharedPreset.GeneratedUTCTicks;
            snapshotTouched   = false;
            return;
        }

        var targetAccount            = account ?? throw new InvalidOperationException("当前未加载账号设备信息。");
        var shouldRestoreSavedPreset = DynamicEnabled && !targetAccount.DeviceProfileDynamicEnabled && !snapshotTouched && savedIndependentPreset != null;

        if (persistChanges)
        {
            deviceProfileService.UpdateSettings
            (
                targetAccount,
                DynamicEnabled,
                PeriodicRefreshEnabled,
                RotationDays
            );
        }
        else
        {
            targetAccount.DeviceProfileDynamicEnabled = DynamicEnabled;
            targetAccount.IsDeviceProfileRotation     = PeriodicRefreshEnabled;
            targetAccount.DeviceProfileRotationDays   = RotationDays;
        }

        if (!DynamicEnabled)
        {
            if (snapshotTouched)
            {
                var preservedPreset = persistChanges ?
                                          deviceProfileService.SaveSelection(targetAccount, snapshot, GeneratedUTCTicks, PresetRemark) :
                                          deviceProfileService.ApplySelection(targetAccount, snapshot, GeneratedUTCTicks, PresetRemark);
                savedIndependentPreset = preservedPreset;
            }

            snapshotTouched = false;
            return;
        }

        var assignedPreset = shouldRestoreSavedPreset ?
                                 SaveAccountDeviceProfileSelection
                                 (
                                     targetAccount,
                                     savedIndependentPreset!.ToSnapshot(),
                                     targetAccount.DeviceProfileLastGeneratedUTCTicks > 0 ?
                                         targetAccount.DeviceProfileLastGeneratedUTCTicks :
                                         savedIndependentPreset.GeneratedUTCTicks,
                                     PresetRemark
                                 ) :
                                 SaveAccountDeviceProfileSelection(targetAccount, snapshot, GeneratedUTCTicks, PresetRemark);

        savedIndependentPreset = assignedPreset;
        GeneratedUTCTicks      = targetAccount.DeviceProfileLastGeneratedUTCTicks;
        snapshotTouched        = false;

        LoadPresets();
        ApplyPreset(assignedPreset);
    }

    public void CreatePreset()
    {
        var snapshot = CreateValidatedSnapshot();
        var created  = deviceProfileService.CreatePreset(snapshot, GeneratedUTCTicks, PresetRemark);

        LoadPresets();
        ApplyPreset(created);

        if (IsSharedMode) deviceProfileService.SaveSharedSelection(created);
        else if (account != null) savedIndependentPreset = deviceProfileService.SaveSelection(account, created);

        snapshotTouched = false;
    }

    public void DeletePreset()
    {
        if (string.IsNullOrWhiteSpace(SelectedPresetID))
            throw new InvalidOperationException("请先选择要删除的预设。");

        var deletedPresetID = SelectedPresetID;
        var replacement     = deviceProfileService.DeletePreset(deletedPresetID, accountService.Accounts);

        LoadPresets();

        if (IsSharedMode) deviceProfileService.SaveSharedSelection(replacement);
        else if (account != null) savedIndependentPreset = deviceProfileService.SaveSelection(account, replacement);

        ApplyPreset(replacement);
        snapshotTouched = false;
    }

    public void Import
    (
        bool   dynamicEnabled,
        bool   periodicRefreshEnabled,
        int    rotationDays,
        string deviceID,
        string macAddress,
        string hostName,
        long   generatedUTCTicks,
        string presetRemark
    )
    {
        if (!TryNormalizeDeviceID(deviceID, out var normalizedDeviceID, out var deviceIDError))
            throw new InvalidOperationException(deviceIDError);

        if (!TryNormalizeMacAddress(macAddress, out var normalizedMacAddress, out var macAddressError))
            throw new InvalidOperationException(macAddressError);

        if (!TryNormalizeHostName(hostName, out var normalizedHostName, out var hostNameError))
            throw new InvalidOperationException(hostNameError);

        if (!IsSharedMode)
        {
            DynamicEnabled         = dynamicEnabled;
            PeriodicRefreshEnabled = periodicRefreshEnabled;
            RotationDays           = AccountService.NormalizeDeviceProfileRotationDays(rotationDays);
        }

        ApplySnapshot
        (
            new DeviceProfileSnapshot
            {
                DeviceID   = normalizedDeviceID,
                MacAddress = normalizedMacAddress,
                HostName   = normalizedHostName
            }
        );

        GeneratedUTCTicks = generatedUTCTicks > 0 ?
                                generatedUTCTicks :
                                DateTimeOffset.UtcNow.UtcTicks;
        PresetRemark    = presetRemark;
        snapshotTouched = true;
    }

    public void RefreshAll()
    {
        ApplySnapshot(FakeMachineInfo.CreateSnapshot());
        TouchGeneratedTime();
    }

    public void UseLocalMachineInfo()
    {
        ApplySnapshot(RealMachineInfo.CreateSnapshot());
        TouchGeneratedTime();
    }

    public void RefreshDeviceID()
    {
        RebuildDeviceIDFromCurrentFields();
        TouchGeneratedTime();
    }

    public void RefreshMacAddress()
    {
        MacAddress = FakeMachineInfo.CreateMacAddress();
        RebuildDeviceIDFromCurrentFields();
        TouchGeneratedTime();
    }

    public void RefreshHostName()
    {
        HostName = FakeMachineInfo.CreateHostName();
        RebuildDeviceIDFromCurrentFields();
        TouchGeneratedTime();
    }

    private static bool TryNormalizeDeviceID
    (
        string     input,
        out string normalizedValue,
        out string errorMessage
    )
    {
        normalizedValue = input.Trim().ToUpperInvariant();

        if (!DeviceIDPattern().IsMatch(normalizedValue))
        {
            errorMessage = "设备 ID 必须是 “32 位十六进制:32 位十六进制:32 位十六进制” 的格式。";
            return false;
        }

        errorMessage = string.Empty;
        return true;
    }

    private static bool TryNormalizeMacAddress
    (
        string     input,
        out string normalizedValue,
        out string errorMessage
    )
    {
        var rawValue = input.Trim().Replace(":", "-", StringComparison.Ordinal);
        var segments = rawValue.Split('-', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        if (segments.Length != 6 ||
            segments.Any(segment => segment.Length != 2 || !byte.TryParse(segment, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _)))
        {
            normalizedValue = string.Empty;
            errorMessage    = "MAC 地址必须是 6 组十六进制字节，例如 “3C-52-82-1A-2B-3C”。";
            return false;
        }

        var bytes = segments
                    .Select(segment => byte.Parse(segment, NumberStyles.HexNumber, CultureInfo.InvariantCulture))
                    .ToArray();

        var isMulticast = (bytes[0] & 0x01) != 0;
        var isAllZero   = bytes.All(static b => b == 0x00);
        var isBroadcast = bytes.All(static b => b == 0xFF);

        if (isMulticast || isAllZero || isBroadcast)
        {
            normalizedValue = string.Empty;
            errorMessage    = "MAC 地址必须是单播地址，且不能为全 00 或全 FF。";
            return false;
        }

        normalizedValue = string.Join("-", bytes.Select(static b => b.ToString("X2", CultureInfo.InvariantCulture)));
        errorMessage    = string.Empty;
        return true;
    }

    private static bool TryNormalizeHostName
    (
        string     input,
        out string normalizedValue,
        out string errorMessage
    )
    {
        normalizedValue = input.Trim();

        if (string.IsNullOrWhiteSpace(normalizedValue))
        {
            errorMessage = "主机名不能为空。";
            return false;
        }

        if (normalizedValue.Length > 63)
        {
            errorMessage = "主机名长度不能超过 63 个字符。";
            return false;
        }

        if (normalizedValue.Any(char.IsWhiteSpace))
        {
            errorMessage = "主机名不能包含空白字符。";
            return false;
        }

        normalizedValue = normalizedValue.ToUpperInvariant();
        errorMessage    = string.Empty;
        return true;
    }

    private void ApplyMode
    (
        bool sharedMode
    )
    {
        if (IsSharedMode == sharedMode)
            return;

        IsSharedMode = sharedMode;

        OnPropertyChanged(nameof(IsSharedMode));
        OnPropertyChanged(nameof(IsAccountMode));
        OnPropertyChanged(nameof(WindowTitle));
        OnPropertyChanged(nameof(ProfileKindText));
        OnPropertyChanged(nameof(DescriptionText));
        OnPropertyChanged(nameof(AccountModeOptionsVisibility));
        OnPropertyChanged(nameof(AccountModeSectionVisibility));
        OnPropertyChanged(nameof(CanEditDeviceDetails));
        OnPropertyChanged(nameof(CanSelectPreset));
    }

    private void LoadPresets()
    {
        Presets.Clear();

        foreach (var preset in deviceProfileService.GetPresets())
            Presets.Add(preset);
    }

    private DeviceProfilePreset GetRequiredSharedPreset() =>
        deviceProfileService.GetSharedPreset();

    private DeviceProfilePreset? GetPreset
    (
        string presetID
    ) =>
        Presets.FirstOrDefault(preset => string.Equals(preset.ID, presetID, StringComparison.Ordinal)) ?? deviceProfileService.FindPreset(presetID);

    private void ApplyPreset
    (
        DeviceProfilePreset preset
    )
    {
        selectedPresetSnapshot = preset.ToSnapshot();
        PresetRemark           = preset.Remark;
        SetSelectedPresetID(preset.ID);
        ApplySnapshot(selectedPresetSnapshot);
    }

    private void ApplySelectedPreset
    (
        string presetID
    )
    {
        var preset = GetPreset(presetID);

        if (preset == null)
        {
            selectedPresetSnapshot = null;
            return;
        }

        selectedPresetSnapshot = preset.ToSnapshot();
        GeneratedUTCTicks      = preset.GeneratedUTCTicks;
        PresetRemark           = preset.Remark;
        snapshotTouched        = false;
        ApplySnapshot(selectedPresetSnapshot);
    }

    private void SetSelectedPresetID
    (
        string presetID
    )
    {
        isApplyingPresetSelection = true;
        SelectedPresetID          = presetID;
        isApplyingPresetSelection = false;
    }

    private void ApplySnapshot
    (
        DeviceProfileSnapshot snapshot
    )
    {
        isApplyingSnapshot = true;

        try
        {
            DeviceID   = snapshot.DeviceID;
            MacAddress = snapshot.MacAddress;
            HostName   = snapshot.HostName;
        }
        finally
        {
            isApplyingSnapshot = false;
        }

        SyncSelectedPresetWithCurrentSnapshot();
    }

    private void OnSnapshotFieldsChanged()
    {
        if (isApplyingSnapshot)
            return;

        SyncSelectedPresetWithCurrentSnapshot();
    }

    private void SyncSelectedPresetWithCurrentSnapshot()
    {
        if (!TryCreateCurrentSnapshot(out var snapshot))
        {
            selectedPresetSnapshot = null;
            if (!isApplyingPresetSelection)
                SetSelectedPresetID(string.Empty);
            return;
        }

        if (!string.IsNullOrWhiteSpace(SelectedPresetID))
        {
            var selectedPreset = GetPreset(SelectedPresetID);

            if (selectedPreset != null && selectedPreset.Matches(snapshot))
            {
                selectedPresetSnapshot = selectedPreset.ToSnapshot();
                return;
            }
        }

        var matchedPreset = Presets.FirstOrDefault(preset => preset.Matches(snapshot));

        if (matchedPreset == null)
        {
            selectedPresetSnapshot = null;
            if (!isApplyingPresetSelection)
                SetSelectedPresetID(string.Empty);
            return;
        }

        selectedPresetSnapshot = matchedPreset.ToSnapshot();
        SetSelectedPresetID(matchedPreset.ID);
    }

    private bool TryCreateCurrentSnapshot
    (
        out DeviceProfileSnapshot snapshot
    )
    {
        if (!TryNormalizeDeviceID(DeviceID, out var normalizedDeviceID, out _)       ||
            !TryNormalizeMacAddress(MacAddress, out var normalizedMacAddress, out _) ||
            !TryNormalizeHostName(HostName, out var normalizedHostName, out _))
        {
            snapshot = null!;
            return false;
        }

        snapshot = new DeviceProfileSnapshot
        {
            DeviceID   = normalizedDeviceID,
            MacAddress = normalizedMacAddress,
            HostName   = normalizedHostName
        };
        return true;
    }

    private void RebuildDeviceIDFromCurrentFields()
    {
        if (!TryNormalizeMacAddress(MacAddress, out var normalizedMacAddress, out _) || !TryNormalizeHostName(HostName, out var normalizedHostName, out _))
        {
            DeviceID = FakeMachineInfo.CreateDeviceID();
            return;
        }

        DeviceID = FakeMachineInfo.CreateDeviceID(normalizedMacAddress, normalizedHostName);
    }

    private DeviceProfilePreset SaveAccountDeviceProfileSelection
    (
        XIVAccount            targetAccount,
        DeviceProfileSnapshot snapshot,
        long                  generatedUTCTicks,
        string?               presetRemark
    ) =>
        persistChanges ?
            deviceProfileService.SaveSelection(targetAccount, snapshot, generatedUTCTicks, presetRemark) :
            deviceProfileService.ApplySelection(targetAccount, snapshot, generatedUTCTicks, presetRemark);

    private DeviceProfileSnapshot CreateValidatedSnapshot()
    {
        if (!TryNormalizeDeviceID(DeviceID, out var normalizedDeviceID, out var deviceIDError))
            throw new InvalidOperationException(deviceIDError);

        if (!TryNormalizeMacAddress(MacAddress, out var normalizedMacAddress, out var macAddressError))
            throw new InvalidOperationException(macAddressError);

        if (!TryNormalizeHostName(HostName, out var normalizedHostName, out var hostNameError))
            throw new InvalidOperationException(hostNameError);

        return new DeviceProfileSnapshot
        {
            DeviceID   = normalizedDeviceID,
            MacAddress = normalizedMacAddress,
            HostName   = normalizedHostName
        };
    }

    private bool HasSnapshotChanged
    (
        DeviceProfileSnapshot snapshot
    ) =>
        selectedPresetSnapshot == null || !selectedPresetSnapshot.Equals(snapshot);

    private void TouchGeneratedTime()
    {
        GeneratedUTCTicks = DateTimeOffset.UtcNow.UtcTicks;
        snapshotTouched   = true;
    }
}
