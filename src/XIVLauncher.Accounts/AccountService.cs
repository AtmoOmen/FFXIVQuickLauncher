using System.Security.Cryptography;
using System.Text;
using Serilog;
using XIVLauncher.Accounts.Cred;
using XIVLauncher.Accounts.DeviceProfiles;
using XIVLauncher.Core;
using XIVLauncher.Game;

namespace XIVLauncher.Accounts;

/// <summary>
///     账号集合管理与跨服务协调.
/// </summary>
public sealed class AccountService : IAccountService
{
    public const int DEFAULT_DEVICE_PROFILE_ROTATION_DAYS = 7;

    private readonly List<XIVAccount> accounts = [];

    private readonly AppPaths appPaths;

    private readonly ICredentialService credentialService;

    private readonly IDeviceProfileService deviceProfileService;

    private readonly AccountRepository repository;

    private readonly IAccountSettingsStore setting;

    public AccountService
    (
        IAccountSettingsStore setting,
        AppPaths              appPaths,
        AccountRepository     repository,
        ICredentialService    credentialService,
        IDeviceProfileService deviceProfileService
    )
    {
        this.setting              = setting;
        this.appPaths             = appPaths;
        this.repository           = repository;
        this.credentialService    = credentialService;
        this.deviceProfileService = deviceProfileService;
    }

    public event EventHandler? AccountsChanged;

    public IReadOnlyList<XIVAccount> Accounts =>
        accounts;

    public XIVAccount? CurrentAccount
    {
        get
        {
            var currentAccount = accounts.FirstOrDefault(account => account.ID == setting.CurrentAccountID) ?? accounts.FirstOrDefault();

            if (currentAccount != null && !string.Equals(setting.CurrentAccountID, currentAccount.ID, StringComparison.Ordinal))
                setting.CurrentAccountID = currentAccount.ID;

            return currentAccount;
        }
        set => setting.CurrentAccountID = value?.ID ?? string.Empty;
    }

    public string CurrentAccountID =>
        setting.CurrentAccountID;

    public bool HasCurrentAccountSelection =>
        !string.IsNullOrWhiteSpace(setting.CurrentAccountID);

    /// <summary>
    ///     规范化设备预设轮换天数, 保证值始终落在有效范围内.
    /// </summary>
    public static int NormalizeDeviceProfileRotationDays
    (
        int rotationDays
    ) =>
        DeviceProfileService.NormalizeRotationDays(rotationDays);

    /// <summary>
    ///     将解析后的设备配置回写到账号.
    /// </summary>
    public static void ApplyResolvedDeviceProfile
    (
        XIVAccount            account,
        ResolvedDeviceProfile resolvedDeviceProfile
    ) =>
        DeviceProfileService.ApplyResolvedDeviceProfile(account, resolvedDeviceProfile);

    /// <summary>
    ///     从磁盘加载账号数据并修复旧数据.
    /// </summary>
    public void Load()
    {
        var storedAccounts = repository.LoadAll();

        accounts.Clear();
        accounts.AddRange(storedAccounts);

        foreach (var account in accounts.ToArray())
        {
            if (string.IsNullOrWhiteSpace(account.UserName) || string.IsNullOrWhiteSpace(account.ID))
                accounts.Remove(account);
        }

        deviceProfileService.MigrateLegacyProfiles(accounts);
        AccountsChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    ///     将当前内存中的全部账号写入数据库.
    /// </summary>
    public void Save()
    {
        ApplySequentialSortOrder();
        repository.UpsertRange(accounts);
    }

    /// <summary>
    ///     将单个账号写入数据库.
    /// </summary>
    public void Save
    (
        XIVAccount account
    ) =>
        repository.Upsert(account);

    /// <summary>
    ///     调整账号排序并写入数据库.
    /// </summary>
    public void MoveAccount
    (
        int from,
        int to
    )
    {
        if (from == to)
            return;

        if (from < 0)
            return;

        if (to < 0)
            return;

        if (from >= accounts.Count)
            return;

        if (to >= accounts.Count)
            return;

        var account = accounts[from];
        accounts.RemoveAt(from);
        accounts.Insert(to, account);

        Save();
    }

    /// <summary>
    ///     添加账号或更新同一账号的现有信息.
    /// </summary>
    public void AddAccount
    (
        XIVAccount account
    )
    {
        if (string.IsNullOrWhiteSpace(account.UserName) || string.IsNullOrWhiteSpace(account.ID))
            throw new Exception($"UserName:{account.UserName} ID:{account.ID} 不能为空");

        var existingAccount = accounts.FirstOrDefault(a => a.Equals(account));

        Log.Verbose("existingAccount: {AccountID}", existingAccount?.ID);

        if (existingAccount != null)
        {
            Log.Verbose("Updating account...");
            existingAccount.ID                                 = account.ID;
            existingAccount.SdoPassword                        = account.SdoPassword;
            existingAccount.WeGameLoginAccount                 = account.WeGameLoginAccount;
            existingAccount.QuickLoginEnabled                  = account.QuickLoginEnabled;
            existingAccount.SdoQuickLoginSecret                = account.SdoQuickLoginSecret;
            existingAccount.WeGameQuickLoginSecret             = account.WeGameQuickLoginSecret;
            existingAccount.LoginSessionSecret                 = account.LoginSessionSecret;
            existingAccount.AreaName                           = account.AreaName;
            existingAccount.DeviceProfileDeviceId              = account.DeviceProfileDeviceId;
            existingAccount.DeviceProfileMacAddress            = account.DeviceProfileMacAddress;
            existingAccount.DeviceProfileHostName              = account.DeviceProfileHostName;
            existingAccount.DeviceProfilePresetId              = account.DeviceProfilePresetId;
            existingAccount.DeviceProfileDynamicEnabled        = account.DeviceProfileDynamicEnabled;
            existingAccount.IsDeviceProfileRotation            = account.IsDeviceProfileRotation;
            existingAccount.DeviceProfileRotationDays          = NormalizeDeviceProfileRotationDays(account.DeviceProfileRotationDays);
            existingAccount.DeviceProfileLastGeneratedUtcTicks = account.DeviceProfileLastGeneratedUtcTicks;

            repository.Upsert(existingAccount);
        }
        else
        {
            account.SortOrder = accounts.Count;

            accounts.Add(account);
            repository.Upsert(account);
        }

        credentialService.ClearUnavailableSecrets(account.ID);
        AccountsChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    ///     删除账号并清理关联数据.
    /// </summary>
    public void RemoveAccount
    (
        XIVAccount account
    )
    {
        account.SdoPassword            = string.Empty;
        account.WeGameQuickLoginSecret = null;
        account.LoginSessionSecret     = null;
        credentialService.ClearUnavailableSecrets(account.ID);
        accounts.Remove(account);

        if (string.Equals(setting.CurrentAccountID, account.ID, StringComparison.Ordinal))
            setting.CurrentAccountID = string.Empty;

        var profileIconPath = Path.Combine
        (
            appPaths.RoamingPath,
            "profileIcons",
            $"{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(account.ID)))}.ico"
        );

        if (File.Exists(profileIconPath))
            File.Delete(profileIconPath);

        if (!string.IsNullOrWhiteSpace(account.DeviceProfilePresetId))
            deviceProfileService.CleanupUnusedPreset(account.DeviceProfilePresetId, accounts);

        ApplySequentialSortOrder();
        repository.UpsertRange(accounts);
        repository.Delete(account.ID);

        AccountsChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    ///     按用户名和账号类型查找账号.
    /// </summary>
    public XIVAccount? FindAccount
    (
        string?        userName,
        XIVAccountType accountType
    ) =>
        string.IsNullOrWhiteSpace(userName) ?
            null :
            accounts.FirstOrDefault(account => account.AccountType == accountType && string.Equals(account.UserName, userName, StringComparison.Ordinal));

    public void ClearCurrentAccount() =>
        setting.CurrentAccountID = string.Empty;

    /// <summary>
    ///     按启动阶段默认值初始化凭据提供程序, 切换成功时落盘.
    /// </summary>
    public async Task<CredTypeApplyResult> InitializeCredProviderAsync
    (
        CredType? requestedType
    )
    {
        var isChanged = requestedType.HasValue && requestedType.Value != credentialService.CurrentCredType;
        var result    = await credentialService.InitializeCredProviderAsync(requestedType, accounts);

        if (isChanged && result.Succeeded)
            Save();

        return result;
    }

    /// <summary>
    ///     切换自动登录使用的凭据类型, 切换成功时落盘.
    /// </summary>
    public async Task<CredTypeApplyResult> ChangeCredTypeAsync
    (
        CredType requestedType
    )
    {
        var isChanged = requestedType != credentialService.CurrentCredType;
        var result    = await credentialService.ChangeCredTypeAsync(requestedType, accounts);

        if (isChanged && result.Succeeded)
            Save();

        return result;
    }

    /// <summary>
    ///     删除设备预设并更新引用它的账号.
    /// </summary>
    public DeviceProfilePreset DeleteDeviceProfilePreset
    (
        string presetId
    ) =>
        deviceProfileService.DeletePreset(presetId, accounts);

    /// <summary>
    ///     按账号解析设备配置.
    /// </summary>
    public ResolvedDeviceProfile ResolveDeviceProfile
    (
        XIVAccount account
    )
    {
        ArgumentNullException.ThrowIfNull(account);

        var trackedAccount = GetTrackedAccount(account);

        return deviceProfileService.Resolve(trackedAccount, accounts.Any(existing => existing.ID == trackedAccount.ID));
    }

    /// <summary>
    ///     按用户名和账号类型解析设备配置.
    /// </summary>
    public ResolvedDeviceProfile ResolveDeviceProfile
    (
        string?        userName,
        XIVAccountType accountType
    ) =>
        deviceProfileService.Resolve(FindAccount(userName, accountType), false);

    private XIVAccount GetTrackedAccount
    (
        XIVAccount account
    ) =>
        accounts.FirstOrDefault(existing => existing.ID == account.ID) ?? account;

    private void ApplySequentialSortOrder()
    {
        for (var i = 0; i < accounts.Count; i++)
            accounts[i].SortOrder = i;
    }
}
