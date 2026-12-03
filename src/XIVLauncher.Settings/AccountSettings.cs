using XIVLauncher.Accounts.Cred;

namespace XIVLauncher.Settings;

public sealed class AccountSettings
{
    /// <summary>当前账户 ID</summary>
    public string CurrentAccountID { get; set; } = string.Empty;

    /// <summary>凭据存储类型</summary>
    public CredType CredType { get; set; } = CredType.WindowsCredManager;
}
