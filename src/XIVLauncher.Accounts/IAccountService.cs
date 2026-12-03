using XIVLauncher.Accounts.Cred;
using XIVLauncher.Accounts.DeviceProfiles;
using XIVLauncher.Game;

namespace XIVLauncher.Accounts;

/// <summary>
///     账号集合管理与跨服务协调.
/// </summary>
public interface IAccountService
{
    event EventHandler? AccountsChanged;

    IReadOnlyList<XIVAccount> Accounts { get; }

    XIVAccount? CurrentAccount { get; set; }

    string CurrentAccountID { get; }

    bool HasCurrentAccountSelection { get; }

    void Load();

    void Save();

    void Save(XIVAccount account);

    void MoveAccount(int from, int to);

    void AddAccount(XIVAccount account);

    void RemoveAccount(XIVAccount account);

    XIVAccount? FindAccount(string? userName, XIVAccountType accountType);

    void ClearCurrentAccount();

    Task<CredTypeApplyResult> InitializeCredProviderAsync(CredType? requestedType);

    Task<CredTypeApplyResult> ChangeCredTypeAsync(CredType requestedType);

    DeviceProfilePreset DeleteDeviceProfilePreset(string presetId);

    ResolvedDeviceProfile ResolveDeviceProfile(XIVAccount account);

    ResolvedDeviceProfile ResolveDeviceProfile(string? userName, XIVAccountType accountType);
}
