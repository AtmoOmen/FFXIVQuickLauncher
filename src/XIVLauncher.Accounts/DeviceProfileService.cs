using System.Text;
using System.Text.Json;
using Serilog;
using XIVLauncher.Accounts.DeviceProfiles;
using XIVLauncher.Core;

namespace XIVLauncher.Accounts;

/// <summary>
///     设备预设的存储、解析、轮换与账号绑定.
/// </summary>
public sealed class DeviceProfileService : IDeviceProfileService
{
    private static readonly JsonSerializerOptions StoreJsonOptions = new() { WriteIndented = true };

    private readonly string legacySharedDeviceProfilePath;

    private readonly string presetStorePath;

    private readonly AccountRepository repository;

    private DeviceProfilePresetStoreState? store;

    public DeviceProfileService
    (
        AppPaths          paths,
        AccountRepository repository
    )
    {
        presetStorePath               = paths.DeviceProfilePresetStorePath;
        legacySharedDeviceProfilePath = paths.SharedDeviceProfilePath;
        this.repository               = repository;
    }

    /// <summary>
    ///     规范化设备预设轮换天数, 保证值始终落在有效范围内.
    /// </summary>
    public static int NormalizeRotationDays
    (
        int rotationDays
    ) =>
        rotationDays < 1 ?
            AccountService.DEFAULT_DEVICE_PROFILE_ROTATION_DAYS :
            rotationDays;

    /// <summary>
    ///     将解析后的设备配置回写到账号.
    /// </summary>
    public static void ApplyResolvedDeviceProfile
    (
        XIVAccount            account,
        ResolvedDeviceProfile resolvedDeviceProfile
    )
    {
        account.DeviceProfileDynamicEnabled = resolvedDeviceProfile.DynamicEnabled;
        account.IsDeviceProfileRotation     = resolvedDeviceProfile.IsRotationEnabled;
        account.DeviceProfileRotationDays   = NormalizeRotationDays(resolvedDeviceProfile.RotationDays);

        if (!resolvedDeviceProfile.DynamicEnabled)
            return;

        ClearLegacySnapshot(account);
        account.DeviceProfilePresetId              = resolvedDeviceProfile.PresetId ?? string.Empty;
        account.DeviceProfileLastGeneratedUtcTicks = resolvedDeviceProfile.LastGeneratedUtcTicks;
    }

    /// <summary>
    ///     获取设备预设列表, 按显示名称升序排列.
    /// </summary>
    public IReadOnlyList<DeviceProfilePreset> GetPresets()
    {
        var state = GetStoreState();
        return [.. state.Presets.OrderBy(preset => preset.DisplayName, StringComparer.Ordinal)];
    }

    public DeviceProfilePreset? FindPreset
    (
        string? presetId
    ) =>
        FindPresetById(GetStoreState(), presetId);

    public DeviceProfilePreset GetSharedPreset()
    {
        var state  = GetStoreState();
        var preset = FindPresetById(state, state.SharedPresetId);
        if (preset != null)
            return preset;

        if (state.Presets.Count != 0)
        {
            var normalizedState = new DeviceProfilePresetStoreState
            {
                Version        = state.Version,
                SharedPresetId = state.Presets[0].Id,
                Presets        = [.. state.Presets]
            };

            PersistStoreState(normalizedState);
            return normalizedState.Presets[0];
        }

        var created = CreatePresetCore(RealMachineInfo.CreateSnapshot(), DateTimeOffset.UtcNow.UtcTicks);
        var fallbackState = new DeviceProfilePresetStoreState
        {
            SharedPresetId = created.Id,
            Presets        = [created]
        };

        PersistStoreState(fallbackState);
        return created;
    }

    /// <summary>
    ///     解析账号当前应使用的设备配置, 必要时同步落盘.
    /// </summary>
    public ResolvedDeviceProfile Resolve
    (
        XIVAccount? account,
        bool        persistChanges
    )
    {
        var sharedPreset = GetSharedPreset();

        if (account == null)
        {
            return new ResolvedDeviceProfile
            (
                sharedPreset.ToSnapshot(),
                null,
                false,
                true,
                AccountService.DEFAULT_DEVICE_PROFILE_ROTATION_DAYS,
                sharedPreset.GeneratedUtcTicks
            );
        }

        var isChanged = NormalizeSettings(account) || MigrateLegacyProfile(account);

        if (!account.DeviceProfileDynamicEnabled)
        {
            if (isChanged && persistChanges)
                repository.Upsert(account);

            return new ResolvedDeviceProfile
            (
                sharedPreset.ToSnapshot(),
                null,
                false,
                account.IsDeviceProfileRotation,
                NormalizeRotationDays(account.DeviceProfileRotationDays),
                sharedPreset.GeneratedUtcTicks
            );
        }

        var nowUtc        = DateTimeOffset.UtcNow;
        var accountPreset = EnsureAccountPreset(account, sharedPreset, nowUtc, ref isChanged);

        if (ShouldRotate(account, nowUtc))
        {
            accountPreset = AssignPresetToAccount(account, FakeMachineInfo.CreateSnapshot(), nowUtc.UtcTicks);
            isChanged     = true;
        }

        if (isChanged && persistChanges)
            repository.Upsert(account);

        return new ResolvedDeviceProfile
        (
            accountPreset.ToSnapshot(),
            account.DeviceProfilePresetId,
            account.DeviceProfileDynamicEnabled,
            account.IsDeviceProfileRotation,
            NormalizeRotationDays(account.DeviceProfileRotationDays),
            account.DeviceProfileLastGeneratedUtcTicks
        );
    }

    /// <summary>
    ///     更新账号的设备预设开关和轮换策略.
    /// </summary>
    public void UpdateSettings
    (
        XIVAccount account,
        bool       dynamicEnabled,
        bool       isDeviceProfileRotation,
        int        rotationDays
    )
    {
        account.DeviceProfileDynamicEnabled = dynamicEnabled;
        account.IsDeviceProfileRotation     = isDeviceProfileRotation;
        account.DeviceProfileRotationDays   = NormalizeRotationDays(rotationDays);

        repository.Upsert(account);
    }

    /// <summary>
    ///     保存账号使用的设备预设选择并落盘.
    /// </summary>
    public DeviceProfilePreset SaveSelection
    (
        XIVAccount            account,
        DeviceProfileSnapshot snapshot,
        long                  generatedUtcTicks,
        string?               remark
    )
    {
        var preset = ApplySelection(account, snapshot, generatedUtcTicks, remark);
        repository.Upsert(account);
        return preset;
    }

    /// <summary>
    ///     将设备快照应用到账号, 但不直接保存.
    /// </summary>
    public DeviceProfilePreset ApplySelection
    (
        XIVAccount            account,
        DeviceProfileSnapshot snapshot,
        long                  generatedUtcTicks,
        string?               remark
    ) =>
        AssignPresetToAccount(account, snapshot, NormalizeGeneratedUtcTicks(generatedUtcTicks), remark);

    /// <summary>
    ///     保存账号设备预设选择, 直接指定预设.
    /// </summary>
    public DeviceProfilePreset SaveSelection
    (
        XIVAccount          account,
        DeviceProfilePreset preset
    )
    {
        var found = FindPreset(preset.Id) ?? throw new InvalidOperationException("目标预设不存在。");

        account.DeviceProfilePresetId              = found.Id;
        account.DeviceProfileLastGeneratedUtcTicks = found.GeneratedUtcTicks;
        ClearLegacySnapshot(account);
        repository.Upsert(account);

        return found;
    }

    /// <summary>
    ///     保存共享设备预设选择.
    /// </summary>
    public DeviceProfilePreset SaveSharedSelection
    (
        DeviceProfileSnapshot snapshot,
        long                  generatedUtcTicks,
        string?               remark
    )
    {
        var state  = GetStoreState();
        var result = FindOrCreatePreset(state, snapshot, NormalizeGeneratedUtcTicks(generatedUtcTicks), remark);

        PersistStoreState
        (
            new DeviceProfilePresetStoreState
            {
                Version        = state.Version,
                SharedPresetId = result.Preset.Id,
                Presets        = result.State.Presets
            }
        );

        return result.Preset;
    }

    /// <summary>
    ///     保存共享设备预设选择, 直接指定预设.
    /// </summary>
    public DeviceProfilePreset SaveSharedSelection
    (
        DeviceProfilePreset preset
    )
    {
        var state = GetStoreState();
        var found = FindPresetById(state, preset.Id) ?? throw new InvalidOperationException("目标预设不存在。");

        PersistStoreState
        (
            new DeviceProfilePresetStoreState
            {
                Version        = state.Version,
                SharedPresetId = found.Id,
                Presets        = state.Presets
            }
        );

        return found;
    }

    /// <summary>
    ///     显式创建新的设备预设.
    /// </summary>
    public DeviceProfilePreset CreatePreset
    (
        DeviceProfileSnapshot snapshot,
        long                  generatedUtcTicks,
        string?               remark
    )
    {
        var state   = GetStoreState();
        var created = CreatePresetCore(snapshot, NormalizeGeneratedUtcTicks(generatedUtcTicks), remark);
        var presets = state.Presets.ToList();
        presets.Insert(0, created);

        PersistStoreState
        (
            new DeviceProfilePresetStoreState
            {
                Version        = state.Version,
                SharedPresetId = state.SharedPresetId,
                Presets        = presets
            }
        );

        return created;
    }

    /// <summary>
    ///     删除设备预设并处理账号引用.
    /// </summary>
    public DeviceProfilePreset DeletePreset
    (
        string                    presetId,
        IReadOnlyList<XIVAccount> accounts
    )
    {
        var state         = GetStoreState();
        var removedPreset = FindPresetById(state, presetId) ?? throw new InvalidOperationException("目标预设不存在。");
        if (state.Presets.Count <= 1)
            throw new InvalidOperationException("至少需要保留一个预设。");

        var presets = state.Presets
                           .Where(preset => !string.Equals(preset.Id, presetId, StringComparison.Ordinal))
                           .ToList();

        var replacementPreset = presets.FirstOrDefault(preset => preset.Matches(removedPreset.ToSnapshot())) ??
                                (string.Equals(state.SharedPresetId, presetId, StringComparison.Ordinal) ?
                                     presets[0] :
                                     FindPresetById(state, state.SharedPresetId) ?? presets[0]);

        PersistStoreState
        (
            new DeviceProfilePresetStoreState
            {
                Version = state.Version,
                SharedPresetId = string.Equals(state.SharedPresetId, presetId, StringComparison.Ordinal) ?
                                     replacementPreset.Id :
                                     state.SharedPresetId,
                Presets = presets
            }
        );

        foreach (var account in accounts.Where(account => string.Equals(account.DeviceProfilePresetId, presetId, StringComparison.Ordinal)).ToArray())
        {
            account.DeviceProfilePresetId              = replacementPreset.Id;
            account.DeviceProfileLastGeneratedUtcTicks = replacementPreset.GeneratedUtcTicks;
            ClearLegacySnapshot(account);
            repository.Upsert(account);
        }

        return replacementPreset;
    }

    /// <summary>
    ///     删除不再被任何账号或共享项引用的预设.
    /// </summary>
    public void CleanupUnusedPreset
    (
        string                    presetId,
        IReadOnlyList<XIVAccount> accounts
    )
    {
        if (string.IsNullOrWhiteSpace(presetId))
            return;

        var state = GetStoreState();

        if (string.Equals(state.SharedPresetId, presetId, StringComparison.Ordinal) ||
            accounts.Any(existing => string.Equals(existing.DeviceProfilePresetId, presetId, StringComparison.Ordinal)))
            return;

        var presets = state.Presets
                           .Where(preset => !string.Equals(preset.Id, presetId, StringComparison.Ordinal))
                           .ToList();

        PersistStoreState
        (
            new DeviceProfilePresetStoreState
            {
                Version        = state.Version,
                SharedPresetId = state.SharedPresetId,
                Presets        = presets
            }
        );
    }

    /// <summary>
    ///     将旧版共享设备信息与账号内嵌设备信息迁移到预设存储.
    /// </summary>
    public void MigrateLegacyProfiles
    (
        IReadOnlyList<XIVAccount> accounts
    )
    {
        _ = GetStoreState();

        foreach (var account in accounts.ToArray())
        {
            if (!MigrateLegacyProfile(account))
                continue;

            repository.Upsert(account);
        }
    }

    private static bool HasDeviceProfile
    (
        DeviceProfileSnapshot snapshot
    ) =>
        !string.IsNullOrWhiteSpace(snapshot.DeviceId) && !string.IsNullOrWhiteSpace(snapshot.MacAddress) && !string.IsNullOrWhiteSpace(snapshot.HostName);

    private static bool HasDeviceProfile
    (
        XIVAccount account
    ) =>
        !string.IsNullOrWhiteSpace(account.DeviceProfileDeviceId)   &&
        !string.IsNullOrWhiteSpace(account.DeviceProfileMacAddress) &&
        !string.IsNullOrWhiteSpace(account.DeviceProfileHostName);

    private static DeviceProfileSnapshot CreateSnapshot
    (
        XIVAccount account
    ) =>
        new()
        {
            DeviceId   = account.DeviceProfileDeviceId,
            MacAddress = account.DeviceProfileMacAddress,
            HostName   = account.DeviceProfileHostName
        };

    private static void ClearLegacySnapshot
    (
        XIVAccount account
    )
    {
        account.DeviceProfileDeviceId   = string.Empty;
        account.DeviceProfileMacAddress = string.Empty;
        account.DeviceProfileHostName   = string.Empty;
    }

    private static bool ShouldRotate
    (
        XIVAccount     account,
        DateTimeOffset nowUtc
    )
    {
        if (!account.DeviceProfileDynamicEnabled || !account.IsDeviceProfileRotation)
            return false;

        if (account.DeviceProfileLastGeneratedUtcTicks <= 0)
            return true;

        var lastGeneratedUtc = new DateTimeOffset(account.DeviceProfileLastGeneratedUtcTicks, TimeSpan.Zero);
        var interval         = TimeSpan.FromDays(NormalizeRotationDays(account.DeviceProfileRotationDays));
        return nowUtc - lastGeneratedUtc >= interval;
    }

    private static bool NormalizeSettings
    (
        XIVAccount account
    )
    {
        var normalizedRotationDays = NormalizeRotationDays(account.DeviceProfileRotationDays);
        var isChanged              = false;

        if (account.DeviceProfileRotationDays != normalizedRotationDays)
        {
            account.DeviceProfileRotationDays = normalizedRotationDays;
            isChanged                         = true;
        }

        return isChanged;
    }

    private static DeviceProfilePresetStoreState? NormalizeStoreState
    (
        DeviceProfilePresetStoreState? state
    )
    {
        if (state is null)
            return null;

        var presets        = new List<DeviceProfilePreset>(state.Presets.Count);
        var sharedPresetId = string.Empty;

        foreach (var preset in state.Presets)
        {
            var snapshot = preset.ToSnapshot();
            if (!HasDeviceProfile(snapshot))
                continue;

            var normalizedPreset = new DeviceProfilePreset
            {
                Id = string.IsNullOrWhiteSpace(preset.Id) ?
                         Guid.NewGuid().ToString("N") :
                         preset.Id,
                Remark            = NormalizePresetRemark(preset.Remark),
                DeviceId          = snapshot.DeviceId,
                MacAddress        = snapshot.MacAddress,
                HostName          = snapshot.HostName,
                GeneratedUtcTicks = NormalizeGeneratedUtcTicks(preset.GeneratedUtcTicks)
            };

            var existingIndex = presets.FindIndex(existing => existing.Matches(snapshot));

            if (existingIndex >= 0)
            {
                var existing                = presets[existingIndex];
                var mergedGeneratedUtcTicks = Math.Max(existing.GeneratedUtcTicks, normalizedPreset.GeneratedUtcTicks);
                var mergedRemark = string.IsNullOrWhiteSpace(existing.Remark) ?
                                       normalizedPreset.Remark :
                                       existing.Remark;
                if (mergedGeneratedUtcTicks != existing.GeneratedUtcTicks || !string.Equals(mergedRemark, existing.Remark, StringComparison.Ordinal))
                    presets[existingIndex] = existing.WithGeneratedUtcTicks(mergedGeneratedUtcTicks, mergedRemark);

                if (string.Equals(state.SharedPresetId, preset.Id, StringComparison.Ordinal))
                    sharedPresetId = presets[existingIndex].Id;

                continue;
            }

            presets.Add(normalizedPreset);

            if (string.Equals(state.SharedPresetId, preset.Id, StringComparison.Ordinal))
                sharedPresetId = normalizedPreset.Id;
        }

        if (presets.Count == 0)
            return null;

        if (string.IsNullOrWhiteSpace(sharedPresetId))
            sharedPresetId = presets[0].Id;

        return new DeviceProfilePresetStoreState
        {
            Version        = 1,
            SharedPresetId = sharedPresetId,
            Presets        = [.. presets]
        };
    }

    private static DeviceProfilePreset? FindPresetById
    (
        DeviceProfilePresetStoreState state,
        string?                       presetId
    ) =>
        string.IsNullOrWhiteSpace(presetId) ?
            null :
            state.Presets.FirstOrDefault(preset => string.Equals(preset.Id, presetId, StringComparison.Ordinal));

    private static (DeviceProfilePresetStoreState State, DeviceProfilePreset Preset) FindOrCreatePreset
    (
        DeviceProfilePresetStoreState state,
        DeviceProfileSnapshot         snapshot,
        long                          generatedUtcTicks,
        string?                       remark = null
    )
    {
        var presets       = state.Presets.ToList();
        var existingIndex = presets.FindIndex(preset => preset.Matches(snapshot));

        if (existingIndex >= 0)
        {
            var existing = presets[existingIndex];
            var normalizedRemark = remark == null ?
                                       existing.Remark :
                                       NormalizePresetRemark(remark);
            var updatedGeneratedTicks = Math.Max(existing.GeneratedUtcTicks, generatedUtcTicks);

            if (existing.GeneratedUtcTicks == updatedGeneratedTicks && string.Equals(existing.Remark, normalizedRemark, StringComparison.Ordinal))
                return (state, existing);

            var updated = existing.WithGeneratedUtcTicks(updatedGeneratedTicks, normalizedRemark);
            presets[existingIndex] = updated;
            var updatedState = new DeviceProfilePresetStoreState
            {
                Version        = state.Version,
                SharedPresetId = state.SharedPresetId,
                Presets        = presets
            };
            return (updatedState, updated);
        }

        var created = CreatePresetCore(snapshot, generatedUtcTicks, remark);
        presets.Add(created);
        var createdState = new DeviceProfilePresetStoreState
        {
            Version        = state.Version,
            SharedPresetId = state.SharedPresetId,
            Presets        = presets
        };
        return (createdState, created);
    }

    private static DeviceProfilePreset CreatePresetCore
    (
        DeviceProfileSnapshot snapshot,
        long                  generatedUtcTicks,
        string?               remark = null
    ) =>
        new()
        {
            Id                = Guid.NewGuid().ToString("N"),
            Remark            = NormalizePresetRemark(remark),
            DeviceId          = snapshot.DeviceId,
            MacAddress        = snapshot.MacAddress,
            HostName          = snapshot.HostName,
            GeneratedUtcTicks = NormalizeGeneratedUtcTicks(generatedUtcTicks)
        };

    private static long NormalizeGeneratedUtcTicks
    (
        long generatedUtcTicks
    ) =>
        generatedUtcTicks > 0 ?
            generatedUtcTicks :
            DateTimeOffset.UtcNow.UtcTicks;

    private static string NormalizePresetRemark
    (
        string? remark
    ) =>
        remark?.Trim() ?? string.Empty;

    private bool MigrateLegacyProfile
    (
        XIVAccount account
    )
    {
        var isChanged = false;

        if (HasDeviceProfile(account))
        {
            var preset = FindOrCreatePreset(CreateSnapshot(account), account.DeviceProfileLastGeneratedUtcTicks);

            if (!string.Equals(account.DeviceProfilePresetId, preset.Id, StringComparison.Ordinal))
            {
                account.DeviceProfilePresetId = preset.Id;
            }

            if (account.DeviceProfileLastGeneratedUtcTicks <= 0)
            {
                account.DeviceProfileLastGeneratedUtcTicks = NormalizeGeneratedUtcTicks(preset.GeneratedUtcTicks);
            }

            ClearLegacySnapshot(account);
            isChanged = true;
        }
        else if (!string.IsNullOrWhiteSpace(account.DeviceProfilePresetId) && FindPreset(account.DeviceProfilePresetId) == null)
        {
            account.DeviceProfilePresetId = string.Empty;
            isChanged                     = true;
        }

        return isChanged;
    }

    private DeviceProfilePreset EnsureAccountPreset
    (
        XIVAccount          account,
        DeviceProfilePreset sharedPreset,
        DateTimeOffset      nowUtc,
        ref bool            isChanged
    )
    {
        var preset = FindPreset(account.DeviceProfilePresetId);
        if (preset != null)
            return preset;

        if (HasDeviceProfile(account))
        {
            preset = AssignPresetToAccount
            (
                account,
                CreateSnapshot(account),
                account.DeviceProfileLastGeneratedUtcTicks > 0 ?
                    account.DeviceProfileLastGeneratedUtcTicks :
                    nowUtc.UtcTicks
            );
            isChanged = true;
            return preset;
        }

        preset    = AssignPresetToAccount(account, sharedPreset.ToSnapshot(), nowUtc.UtcTicks);
        isChanged = true;
        return preset;
    }

    private DeviceProfilePreset AssignPresetToAccount
    (
        XIVAccount            account,
        DeviceProfileSnapshot snapshot,
        long                  generatedUtcTicks,
        string?               remark = null
    )
    {
        var normalizedTicks = NormalizeGeneratedUtcTicks(generatedUtcTicks);
        var preset          = FindOrCreatePreset(snapshot, normalizedTicks, remark);

        account.DeviceProfilePresetId              = preset.Id;
        account.DeviceProfileLastGeneratedUtcTicks = normalizedTicks;
        ClearLegacySnapshot(account);
        return preset;
    }

    private DeviceProfilePreset FindOrCreatePreset
    (
        DeviceProfileSnapshot snapshot,
        long                  generatedUtcTicks,
        string?               remark = null
    )
    {
        var state  = GetStoreState();
        var result = FindOrCreatePreset(state, snapshot, NormalizeGeneratedUtcTicks(generatedUtcTicks), remark);
        PersistStoreState(result.State);
        return result.Preset;
    }

    private DeviceProfilePresetStoreState GetStoreState()
    {
        store ??= LoadOrCreateStoreState();
        return store ?? throw new InvalidOperationException("设备预设状态尚未初始化");
    }

    private DeviceProfilePresetStoreState LoadOrCreateStoreState()
    {
        try
        {
            if (File.Exists(presetStorePath))
            {
                var json       = File.ReadAllText(presetStorePath, Encoding.UTF8);
                var stored     = JsonSerializer.Deserialize<DeviceProfilePresetStoreState>(json, StoreJsonOptions);
                var normalized = NormalizeStoreState(stored);

                if (normalized != null)
                {
                    store = normalized;
                    PersistStoreState(normalized);
                    return normalized;
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "读取设备信息预设失败，将重新生成。");
        }

        var legacyPreset = LoadLegacySharedPreset() ?? CreatePresetCore(RealMachineInfo.CreateSnapshot(), DateTimeOffset.UtcNow.UtcTicks);

        var state = new DeviceProfilePresetStoreState
        {
            SharedPresetId = legacyPreset.Id,
            Presets        = [legacyPreset]
        };

        store = state;
        PersistStoreState(state);
        TryDeleteLegacySharedProfileFile();
        return state;
    }

    private DeviceProfilePreset? LoadLegacySharedPreset()
    {
        try
        {
            if (!File.Exists(legacySharedDeviceProfilePath))
                return null;

            var json   = File.ReadAllText(legacySharedDeviceProfilePath, Encoding.UTF8);
            var legacy = JsonSerializer.Deserialize<DeviceProfilePreset>(json, StoreJsonOptions);
            if (legacy == null || !HasDeviceProfile(legacy.ToSnapshot()))
                return null;

            return new DeviceProfilePreset
            {
                Id                = Guid.NewGuid().ToString("N"),
                Remark            = NormalizePresetRemark(legacy.Remark),
                DeviceId          = legacy.DeviceId,
                MacAddress        = legacy.MacAddress,
                HostName          = legacy.HostName,
                GeneratedUtcTicks = NormalizeGeneratedUtcTicks(legacy.GeneratedUtcTicks)
            };
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "读取旧版共享设备信息失败，将重新生成。");
            return null;
        }
    }

    private void TryDeleteLegacySharedProfileFile()
    {
        try
        {
            if (File.Exists(legacySharedDeviceProfilePath))
                File.Delete(legacySharedDeviceProfilePath);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "删除旧版共享设备信息文件失败。");
        }
    }

    private void PersistStoreState
    (
        DeviceProfilePresetStoreState state
    )
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(presetStorePath)!);
            var json = JsonSerializer.Serialize(state, StoreJsonOptions);
            File.WriteAllText(presetStorePath, json, new UTF8Encoding(false));
            store = state;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "保存设备信息预设失败。");
        }
    }
}
