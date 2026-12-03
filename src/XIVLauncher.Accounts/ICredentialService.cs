using XIVLauncher.Accounts.Cred;

namespace XIVLauncher.Accounts;

/// <summary>
///     账号凭据的加解密与凭据提供者切换.
/// </summary>
public interface ICredentialService
{
    ICredProvider CredProvider { get; }

    CredType CurrentCredType { get; }

    bool HasUnavailableSavedSecrets { get; }

    Task<string?> Encrypt(string? text);

    Task<string?> Decrypt(string? text);

    Task<CredTypeApplyResult> InitializeCredProviderAsync(CredType? requestedType, IReadOnlyList<XIVAccount> accounts);

    Task<bool> IsCredTypeSupportedAsync(CredType type);

    Task<CredTypeApplyResult> ChangeCredTypeAsync(CredType requestedType, IReadOnlyList<XIVAccount> accounts, bool isStartup = false);

    bool HasUnavailableSecrets(XIVAccount? account);

    void ClearUnavailableSecrets(string? accountId);
}
