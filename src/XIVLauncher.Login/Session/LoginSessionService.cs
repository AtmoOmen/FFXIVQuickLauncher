using System.Runtime.CompilerServices;
using System.Text.Json;
using Serilog;
using XIVLauncher.Accounts;
using XIVLauncher.Accounts.DeviceProfiles;
using XIVLauncher.Game;
using XIVLauncher.Login.Channels;
using XIVLauncher.Login.Client;
using XIVLauncher.Login.Exceptions;
using XIVLauncher.Login.Models;
using XIVLauncher.Login.Workflow;

namespace XIVLauncher.Login.Session;

public sealed class LoginSessionService
(
    IAccountService    accountService,
    ICredentialService credentialService,
    ILoginClient       loginClient
) : ILoginSessionService
{
    private readonly ConditionalWeakTable<GameLaunchContext, SemaphoreSlim> sessionLocks = [];

    public Task<string> AcquireGameSessionTicketAsync
    (
        GameLaunchContext context,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(context);

        return ExecuteWithSessionAsync
        (
            context,
            async (oauthLogin, deviceProfile, ct) =>
            {
                using var loginContext = new LoginChannelContext(deviceProfile, context.AreaID);
                var       sessionID    = await loginContext.GetSessionIDAsync(oauthLogin.TGT!, oauthLogin.GUID!, ct).ConfigureAwait(false);

                if (string.IsNullOrWhiteSpace(sessionID))
                    throw new InvalidOperationException("登录服务器返回的 session ticket 为空");

                oauthLogin.SessionID = sessionID;
                return sessionID;
            },
            cancellationToken
        );
    }

    public Task<Uri> AcquireWebLoginURIAsync
    (
        GameLaunchContext context,
        string            serviceURL,
        string            appID,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(context);

        return ExecuteWithSessionAsync
        (
            context,
            async (oauthLogin, deviceProfile, ct) =>
            {
                using var loginContext = new LoginChannelContext(deviceProfile, context.AreaID);
                return await loginContext.GetWebLoginURIAsync(oauthLogin.TGT!, oauthLogin.GUID!, serviceURL, appID, ct).ConfigureAwait(false);
            },
            cancellationToken
        );
    }

    public async Task<OAuthLoginResult?> TrySilentLoginAsync
    (
        XIVAccount        account,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(account);

        if (credentialService.HasUnavailableSecrets(account))
            return null;

        var deviceProfile = accountService.ResolveDeviceProfile(account).Snapshot;
        return await TrySilentLoginCoreAsync(account, deviceProfile, cancellationToken).ConfigureAwait(false);
    }

    private async Task<TResult> ExecuteWithSessionAsync<TResult>
    (
        GameLaunchContext                                                               context,
        Func<OAuthLoginResult, DeviceProfileSnapshot, CancellationToken, Task<TResult>> operation,
        CancellationToken                                                               cancellationToken
    )
    {
        var sessionLock = sessionLocks.GetValue(context, static _ => new SemaphoreSlim(1, 1));
        await sessionLock.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            if (context.IsSessionExpired)
                throw new LoginSessionExpiredException("登录会话已过期，请重新登录");

            var oauthLogin = context.LoginResult.OAuthLogin;

            if (oauthLogin == null)
                throw new LoginSessionExpiredException("当前登录上下文不存在，请重新登录");

            if (string.IsNullOrWhiteSpace(oauthLogin.TGT) ||
                string.IsNullOrWhiteSpace(oauthLogin.GUID))
            {
                context.IsSessionExpired = true;
                throw new LoginSessionExpiredException("当前登录会话缺少有效票据，请重新登录");
            }

            if (oauthLogin.DeviceProfile is not { } deviceProfile)
            {
                context.IsSessionExpired = true;
                throw new LoginSessionExpiredException("当前登录会话缺少设备信息，请重新登录");
            }

            try
            {
                return await operation(oauthLogin, deviceProfile, cancellationToken).ConfigureAwait(false);
            }
            catch (LoginException ex)
            {
                Log.Warning(ex, "[LoginSession] 当前会话换票失败 (ErrorCode={ErrorCode})，尝试静默续期", ex.ErrorCode);

                var renewed = await TryRenewSessionAsync(context, oauthLogin, cancellationToken).ConfigureAwait(false);

                if (!renewed)
                {
                    MarkSessionExpired(context, oauthLogin);
                    throw new LoginSessionExpiredException("登录会话已过期，请重新登录", ex);
                }

                try
                {
                    return await operation(oauthLogin, oauthLogin.DeviceProfile!, cancellationToken).ConfigureAwait(false);
                }
                catch (LoginException retryEx)
                {
                    Log.Error(retryEx, "[LoginSession] 静默续期后换票仍然失败 (ErrorCode={ErrorCode})", retryEx.ErrorCode);
                    MarkSessionExpired(context, oauthLogin);
                    throw new LoginSessionExpiredException("登录会话已过期，请重新登录", retryEx);
                }
            }
        }
        finally
        {
            sessionLock.Release();
        }
    }

    private async Task<bool> TryRenewSessionAsync
    (
        GameLaunchContext context,
        OAuthLoginResult  oauthLogin,
        CancellationToken cancellationToken
    )
    {
        if (context.IsTemporarySession)
        {
            Log.Information("[LoginSession] 临时会话不执行静默续期");
            return false;
        }

        var account = accountService.FindAccount(oauthLogin.InputUserID, context.AccountType);

        if (account == null ||
            credentialService.HasUnavailableSecrets(account))
        {
            Log.Information("[LoginSession] 未找到可用已保存账号凭据，跳过静默续期");
            return false;
        }

        var deviceProfile = oauthLogin.DeviceProfile ?? accountService.ResolveDeviceProfile(account).Snapshot;
        var renewedOAuth  = await TrySilentLoginCoreAsync(account, deviceProfile, cancellationToken).ConfigureAwait(false);

        if (renewedOAuth == null)
            return false;

        ApplyRenewedSession(oauthLogin, renewedOAuth, deviceProfile);
        return true;
    }

    private async Task<OAuthLoginResult?> TrySilentLoginCoreAsync
    (
        XIVAccount            account,
        DeviceProfileSnapshot deviceProfile,
        CancellationToken     cancellationToken
    )
    {
        try
        {
            if (account.AccountType == XIVAccountType.WeGame)
                return await TrySilentWeGameLoginAsync(account, deviceProfile, cancellationToken).ConfigureAwait(false);

            if (account.QuickLoginEnabled &&
                !string.IsNullOrWhiteSpace(account.SdoQuickLoginSecret))
            {
                var quickResult = await TrySilentSdoQuickLoginAsync(account, deviceProfile, cancellationToken).ConfigureAwait(false);

                if (quickResult != null)
                    return quickResult;
            }

            if (!string.IsNullOrWhiteSpace(account.SdoPassword))
                return await TrySilentSdoStaticLoginAsync(account, deviceProfile, cancellationToken).ConfigureAwait(false);

            return null;
        }
        finally
        {
            await credentialService.CredProvider.ClearCache().ConfigureAwait(false);
        }
    }

    private async Task<OAuthLoginResult?> TrySilentSdoQuickLoginAsync
    (
        XIVAccount            account,
        DeviceProfileSnapshot deviceProfile,
        CancellationToken     cancellationToken
    )
    {
        var secret = await credentialService.Decrypt(account.SdoQuickLoginSecret).ConfigureAwait(false);

        if (string.IsNullOrWhiteSpace(secret))
            return null;

        try
        {
            var loginResult = await loginClient.LoginAsync
                              (
                                  LoginType.QuickLogin,
                                  new LoginRequest
                                  {
                                      Account           = account.UserName,
                                      Secret            = secret,
                                      QuickLoginEnabled = true,
                                      DeviceProfile     = deviceProfile
                                  },
                                  cancellationToken
                              ).ConfigureAwait(false);

            if (loginResult is not { State: LoginState.Ok, OAuthLogin: { TGT.Length: > 0, GUID.Length: > 0 } renewedOAuth })
                return null;

            renewedOAuth.DeviceProfile = deviceProfile;

            if (!string.IsNullOrWhiteSpace(renewedOAuth.QuickLoginSecret))
                account.SdoQuickLoginSecret = await credentialService.Encrypt(renewedOAuth.QuickLoginSecret).ConfigureAwait(false) ?? string.Empty;

            await PersistLoginSessionAsync(account, renewedOAuth, deviceProfile).ConfigureAwait(false);
            Log.Information("[LoginSession] 已通过 SDO 快速登录凭据完成静默登录");
            return renewedOAuth;
        }
        catch (LoginException ex)
        {
            Log.Warning(ex, "[LoginSession] SDO 快速登录静默续期失败 (ErrorCode={ErrorCode})", ex.ErrorCode);

            if (ex.RemoveQuickLoginSecret)
            {
                account.SdoQuickLoginSecret = string.Empty;
                accountService.Save(account);
            }

            return null;
        }
    }

    private async Task<OAuthLoginResult?> TrySilentWeGameLoginAsync
    (
        XIVAccount            account,
        DeviceProfileSnapshot deviceProfile,
        CancellationToken     cancellationToken
    )
    {
        if (string.IsNullOrWhiteSpace(account.WeGameQuickLoginSecret))
            return null;

        var secret = await credentialService.Decrypt(account.WeGameQuickLoginSecret).ConfigureAwait(false);

        if (string.IsNullOrWhiteSpace(secret))
            return null;

        try
        {
            var loginResult = await loginClient.LoginAsync
                              (
                                  LoginType.WeGame,
                                  new LoginRequest
                                  {
                                      Account           = account.UserName,
                                      Secret            = secret,
                                      QuickLoginEnabled = account.QuickLoginEnabled,
                                      DeviceProfile     = deviceProfile
                                  },
                                  cancellationToken
                              ).ConfigureAwait(false);

            if (loginResult is not { State: LoginState.Ok, OAuthLogin: { TGT.Length: > 0, GUID.Length: > 0 } renewedOAuth })
                return null;

            renewedOAuth.DeviceProfile = deviceProfile;
            await PersistLoginSessionAsync(account, renewedOAuth, deviceProfile).ConfigureAwait(false);
            Log.Information("[LoginSession] 已通过 WeGame 凭据完成静默登录");
            return renewedOAuth;
        }
        catch (LoginException ex)
        {
            Log.Warning(ex, "[LoginSession] WeGame 静默续期失败 (ErrorCode={ErrorCode})", ex.ErrorCode);

            if (ex.ErrorCode == (int)LoginExceptionCode.ThirdPartyVerificationFailed)
            {
                account.WeGameQuickLoginSecret = null;
                accountService.Save(account);
            }

            return null;
        }
    }

    private async Task<OAuthLoginResult?> TrySilentSdoStaticLoginAsync
    (
        XIVAccount            account,
        DeviceProfileSnapshot deviceProfile,
        CancellationToken     cancellationToken
    )
    {
        var password = await credentialService.Decrypt(account.SdoPassword).ConfigureAwait(false);

        if (string.IsNullOrWhiteSpace(password))
            return null;

        try
        {
            var loginResult = await loginClient.LoginAsync
                              (
                                  LoginType.Static,
                                  new LoginRequest
                                  {
                                      Account           = account.UserName,
                                      Secret            = password,
                                      QuickLoginEnabled = account.QuickLoginEnabled,
                                      DeviceProfile     = deviceProfile
                                  },
                                  cancellationToken
                              ).ConfigureAwait(false);

            if (loginResult is not { State: LoginState.Ok, OAuthLogin: { TGT.Length: > 0, GUID.Length: > 0 } renewedOAuth })
                return null;

            renewedOAuth.DeviceProfile = deviceProfile;

            if (account.QuickLoginEnabled)
                await PersistLoginSessionAsync(account, renewedOAuth, deviceProfile).ConfigureAwait(false);

            Log.Information("[LoginSession] 已通过静态密码完成静默登录");
            return renewedOAuth;
        }
        catch (LoginException ex)
        {
            Log.Warning(ex, "[LoginSession] 静态密码静默续期失败或命中风控验证 (ErrorCode={ErrorCode})", ex.ErrorCode);
            return null;
        }
    }

    private static void ApplyRenewedSession
    (
        OAuthLoginResult      target,
        OAuthLoginResult      renewed,
        DeviceProfileSnapshot deviceProfile
    )
    {
        target.TGT           = renewed.TGT;
        target.GUID          = renewed.GUID;
        target.DeviceProfile = deviceProfile;

        if (!string.IsNullOrWhiteSpace(renewed.QuickLoginSecret))
            target.QuickLoginSecret = renewed.QuickLoginSecret;
    }

    private async Task PersistLoginSessionAsync
    (
        XIVAccount            account,
        OAuthLoginResult      oauthLogin,
        DeviceProfileSnapshot deviceProfile
    )
    {
        if (string.IsNullOrWhiteSpace(oauthLogin.TGT) ||
            string.IsNullOrWhiteSpace(oauthLogin.GUID))
            return;

        var session = new SavedLoginSession
        {
            AccountID     = account.ID,
            SndaID        = oauthLogin.SndaID,
            TGT           = oauthLogin.TGT,
            GUID          = oauthLogin.GUID,
            DeviceProfile = deviceProfile
        };

        account.LoginSessionSecret = await credentialService.Encrypt(JsonSerializer.Serialize(session)).ConfigureAwait(false);
        accountService.Save(account);
    }

    private void MarkSessionExpired
    (
        GameLaunchContext context,
        OAuthLoginResult  oauthLogin
    )
    {
        context.IsSessionExpired = true;
        oauthLogin.TGT           = null;
        oauthLogin.GUID          = null;

        var account = accountService.FindAccount(oauthLogin.InputUserID, context.AccountType);

        if (account == null ||
            string.IsNullOrEmpty(account.LoginSessionSecret))
            return;

        account.LoginSessionSecret = null;
        accountService.Save(account);
    }
}
