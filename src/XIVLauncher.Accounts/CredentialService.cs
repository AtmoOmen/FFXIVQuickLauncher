using Serilog;
using XIVLauncher.Accounts.Cred;
using XIVLauncher.Accounts.Cred.Providers;
using XIVLauncher.Core;

namespace XIVLauncher.Accounts;

/// <summary>
///     凭据提供者的选择、切换与账号密文的加解密.
/// </summary>
public sealed class CredentialService : ICredentialService
{
    private const CredType DEFAULT_CRED_TYPE = CredType.WindowsCredManager;

    private readonly CredData credData;

    private readonly HashSet<string> unavailableSavedSecretAccountIds = [];

    public CredentialService
    (
        AppPaths paths
    )
    {
        credData     = new CredData("XIVLauncherCN", paths.CredentialStorePath);
        CredProvider = GetCredProvider(DEFAULT_CRED_TYPE);
    }

    public ICredProvider CredProvider { get; private set; }

    public CredType CurrentCredType { get; private set; } = DEFAULT_CRED_TYPE;

    public bool HasUnavailableSavedSecrets =>
        unavailableSavedSecretAccountIds.Count != 0;

    /// <summary>
    ///     使用当前凭据提供程序加密文本.
    /// </summary>
    /// <returns>加密后的文本, 失败时返回 <see langword="null" /></returns>
    public async Task<string?> Encrypt
    (
        string? text
    )
    {
        try
        {
            if (text is null)
                return null;

            return await CredProvider.Encrypt(text);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to encrypt text");
        }

        return null;
    }

    /// <summary>
    ///     使用当前凭据提供程序解密文本.
    /// </summary>
    /// <returns>解密后的文本, 失败时返回 <see langword="null" /></returns>
    public async Task<string?> Decrypt
    (
        string? text
    )
    {
        try
        {
            if (text is null)
                return null;

            return await CredProvider.Decrypt(text);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to decrypt text");
        }

        return null;
    }

    /// <summary>
    ///     按启动阶段默认值初始化凭据提供程序.
    /// </summary>
    public Task<CredTypeApplyResult> InitializeCredProviderAsync
    (
        CredType?                 requestedType,
        IReadOnlyList<XIVAccount> accounts
    ) =>
        ChangeCredTypeAsync(requestedType.GetValueOrDefault(DEFAULT_CRED_TYPE), accounts, true);

    /// <summary>
    ///     判断指定凭据类型在当前设备上是否可用.
    /// </summary>
    public async Task<bool> IsCredTypeSupportedAsync
    (
        CredType type
    ) =>
        await GetCredProvider(type).IsSupported();

    /// <summary>
    ///     切换自动登录使用的凭据类型, 成功时账号密文已被重写但尚未落盘.
    /// </summary>
    public async Task<CredTypeApplyResult> ChangeCredTypeAsync
    (
        CredType                  requestedType,
        IReadOnlyList<XIVAccount> accounts,
        bool                      isStartup = false
    )
    {
        if (requestedType == CurrentCredType)
        {
            return new CredTypeApplyResult
            (
                true,
                requestedType,
                CurrentCredType,
                HasUnavailableSavedSecrets: HasUnavailableSavedSecrets
            );
        }

        var previousCredType = CurrentCredType;
        var oldCred          = CredProvider;
        var newCred          = GetCredProvider(requestedType);
        var isSupported      = await newCred.IsSupported();

        if (!isSupported)
        {
            if (isStartup && requestedType == CredType.WindowsHello)
                return await ApplyStartupFallbackAsync(requestedType, accounts);

            var unsupportedMessage = requestedType == CredType.WindowsHello ?
                                         "当前设备不支持 Windows Hello，请改用系统凭据管理器。" :
                                         $"当前设备不支持 {requestedType.GetDisplayName()}。";

            Log.Warning("凭据类型 {CredType} 在当前设备不可用", requestedType.GetDisplayName());

            return new CredTypeApplyResult
            (
                false,
                requestedType,
                CurrentCredType,
                HasUnavailableSavedSecrets: HasUnavailableSavedSecrets,
                UserMessage: unsupportedMessage
            );
        }

        try
        {
            if (!ReferenceEquals(oldCred, newCred))
            {
                var testText  = EncryptionHelper.GetRandomHexString(32);
                var encrypted = await newCred.Encrypt(testText);
                var decrypted = await newCred.Decrypt(encrypted);
                if (testText != decrypted)
                    throw new Exception($"Cred type: {requestedType} test failed");
            }

            Log.Information
            (
                "开始切换自动登录加密方式：{OldCredType} -> {NewCredType}",
                previousCredType.GetDisplayName(),
                requestedType.GetDisplayName()
            );

            foreach (var item in accounts)
            {
                if (HasUnavailableSecrets(item))
                {
                    Log.Warning("账号 {AccountID} 存在当前会话不可读的旧密文，已跳过迁移", item.ID);
                    continue;
                }

                item.SdoPassword            = await ConvertSecretAsync(oldCred, newCred, item.SdoPassword,         item.ID, "登录密码")     ?? string.Empty;
                item.SdoQuickLoginSecret    = await ConvertSecretAsync(oldCred, newCred, item.SdoQuickLoginSecret, item.ID, "盛趣快速登录凭据") ?? string.Empty;
                item.WeGameQuickLoginSecret = await ConvertSecretAsync(oldCred, newCred, item.WeGameQuickLoginSecret, item.ID, "WeGame 快速登录凭据");
                item.LoginSessionSecret     = await ConvertSecretAsync(oldCred, newCred, item.LoginSessionSecret,     item.ID, "登录会话");
            }

            CurrentCredType = requestedType;
            CredProvider    = newCred;

            Log.Information
            (
                "自动登录加密方式切换完成：{OldCredType} -> {NewCredType}",
                previousCredType.GetDisplayName(),
                requestedType.GetDisplayName()
            );

            return new CredTypeApplyResult
            (
                true,
                requestedType,
                requestedType,
                HasUnavailableSavedSecrets: HasUnavailableSavedSecrets
            );
        }
        catch (Exception ex)
        {
            Log.Error(ex, "切换自动登录加密方式失败, 目标：{CredType}", requestedType.GetDisplayName());

            return new CredTypeApplyResult
            (
                false,
                requestedType,
                CurrentCredType,
                HasUnavailableSavedSecrets: HasUnavailableSavedSecrets,
                UserMessage: $"切换到 {requestedType.GetDisplayName()} 失败，请稍后重试。"
            );
        }
    }

    /// <summary>
    ///     判断账号是否持有当前会话不可读取的旧密文.
    /// </summary>
    public bool HasUnavailableSecrets
    (
        XIVAccount? account
    ) =>
        account is not null && unavailableSavedSecretAccountIds.Contains(account.ID);

    public void ClearUnavailableSecrets
    (
        string? accountId
    )
    {
        if (string.IsNullOrWhiteSpace(accountId))
            return;

        unavailableSavedSecretAccountIds.Remove(accountId);
    }

    private async Task<CredTypeApplyResult> ApplyStartupFallbackAsync
    (
        CredType                  requestedType,
        IReadOnlyList<XIVAccount> accounts
    )
    {
        var fallbackCred      = GetCredProvider(DEFAULT_CRED_TYPE);
        var fallbackSupported = await fallbackCred.IsSupported();
        if (!fallbackSupported)
            throw new InvalidOperationException($"默认凭据类型 {DEFAULT_CRED_TYPE} 当前不可用");

        CredProvider    = fallbackCred;
        CurrentCredType = DEFAULT_CRED_TYPE;
        MarkUnavailableSecretsFromExistingAccounts(accounts);

        const string USER_MESSAGE = "当前设备不支持 Windows Hello，已自动切换为系统凭据管理器，并关闭自动登录。此前保存的密码或自动登录凭据需要重新输入后再保存。";

        Log.Warning
        (
            "当前设备不支持 {RequestedCredType}，已自动切换为 {FallbackCredType}，并关闭自动登录",
            requestedType.GetDisplayName(),
            DEFAULT_CRED_TYPE.GetDisplayName()
        );

        return new CredTypeApplyResult
        (
            true,
            requestedType,
            DEFAULT_CRED_TYPE,
            true,
            HasUnavailableSavedSecrets,
            USER_MESSAGE
        );
    }

    private void MarkUnavailableSecretsFromExistingAccounts
    (
        IReadOnlyList<XIVAccount> accounts
    )
    {
        unavailableSavedSecretAccountIds.Clear();

        foreach (var account in accounts.Where(HasStoredSecrets))
            unavailableSavedSecretAccountIds.Add(account.ID);
    }

    private static bool HasStoredSecrets
    (
        XIVAccount account
    ) =>
        !string.IsNullOrWhiteSpace(account.SdoPassword)            ||
        !string.IsNullOrWhiteSpace(account.SdoQuickLoginSecret)    ||
        !string.IsNullOrWhiteSpace(account.WeGameQuickLoginSecret) ||
        !string.IsNullOrWhiteSpace(account.LoginSessionSecret);

    private ICredProvider GetCredProvider
    (
        CredType type
    ) =>
        type switch
        {
            CredType.WindowsCredManager => new CredentialManager(credData),
            CredType.WindowsHello       => new WindowsHello(credData),
            CredType.NoEncryption       => new NoCred(),
            _                           => throw new ArgumentOutOfRangeException(nameof(type), type, "未知的凭据类型")
        };

    private static async Task<string?> ConvertSecretAsync
    (
        ICredProvider oldCred,
        ICredProvider newCred,
        string?       secret,
        string        accountId,
        string        secretName
    )
    {
        if (string.IsNullOrWhiteSpace(secret))
            return secret;

        try
        {
            var plainText = await oldCred.Decrypt(secret);
            if (plainText is null)
                throw new InvalidOperationException($"账号 {accountId} 的 {secretName} 解密结果为空");

            return await newCred.Encrypt(plainText) ?? throw new InvalidOperationException($"账号 {accountId} 的 {secretName} 加密结果为空");
        }
        catch (Exception ex)
        {
            Log.Error(ex, "迁移账号 {AccountID} 的 {SecretName} 失败", accountId, secretName);
            return secret;
        }
    }
}
