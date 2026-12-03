using System.Text.Json;
using Serilog;
using XIVLauncher.Accounts;
using XIVLauncher.Accounts.DeviceProfiles;
using XIVLauncher.Game;
using XIVLauncher.Login.Channels;
using XIVLauncher.Login.Client;
using XIVLauncher.Login.Exceptions;
using XIVLauncher.Login.Models;
using XIVLauncher.Login.WeGame;

namespace XIVLauncher.Login.Workflow;

public sealed class LoginWorkflowService
(
    IAccountService                accountService,
    ICredentialService             credentialService,
    IDeviceProfileService          deviceProfileService,
    ILoginClient                   loginClient,
    IWeGameTokenCaptureCoordinator weGameTokenCaptureCoordinator
)
{
    private readonly SavedAccountLoginResolver          savedAccountLoginResolver          = new(accountService, credentialService, weGameTokenCaptureCoordinator);
    private readonly NewAccountDeviceProfileCoordinator newAccountDeviceProfileCoordinator = new(accountService, deviceProfileService);

    public async Task<LoginWorkflowResult?> ExecuteAsync
    (
        LoginWorkflowRequest request
    )
    {
        if (request.IsAutomaticLogin)
            return await RestoreSavedSessionAsync(request).ConfigureAwait(false);

        var resolvedLoginState = await savedAccountLoginResolver.ResolveAsync(request);
        if (resolvedLoginState == null)
            return null;

        var deviceProfilePreparation = newAccountDeviceProfileCoordinator.Prepare(request, resolvedLoginState);
        if (deviceProfilePreparation == null)
            return null;

        var         deviceProfileSnapshot = deviceProfilePreparation.ResolvedDeviceProfile.Snapshot;
        LoginResult loginResult;

        try
        {
            loginResult = await LoginAsync
                          (
                              request,
                              resolvedLoginState.FinalLoginType,
                              resolvedLoginState.RequestedLoginType,
                              resolvedLoginState.Username,
                              resolvedLoginState.Secret,
                              deviceProfilePreparation.LoginQuickLoginEnabled,
                              deviceProfileSnapshot
                          ).ConfigureAwait(false);
        }
        catch (LoginException) when (resolvedLoginState is
                                     {
                                         RequestedLoginType: LoginType.WeGame,
                                         UsedSavedCredential: true,
                                         SavedAccount: not null
                                     })
        {
            resolvedLoginState.SavedAccount.WeGameQuickLoginSecret = null;
            accountService.Save(resolvedLoginState.SavedAccount);
            throw;
        }

        var postQrResult = newAccountDeviceProfileCoordinator.ApplyAfterQrLogin(request, deviceProfilePreparation, resolvedLoginState, loginResult);
        if (postQrResult == null)
            return null;

        loginResult = postQrResult.LoginResult;
        var resolvedDeviceProfile = postQrResult.ResolvedDeviceProfile;
        var pendingNewAccount     = postQrResult.PendingNewAccount;
        deviceProfileSnapshot = resolvedDeviceProfile.Snapshot;

        if (deviceProfilePreparation.RequiresNewAccountDeviceProfileSetup       &&
            resolvedLoginState.RequestedLoginType == LoginType.QRCode           &&
            loginResult is { State: LoginState.Ok, OAuthLogin: { } oAuthLogin } &&
            pendingNewAccount?.DeviceProfileDynamicEnabled == true)
        {
            loginResult = await LoginAsync
                          (
                              request,
                              LoginType.QuickLogin,
                              LoginType.QuickLogin,
                              oAuthLogin.InputUserID,
                              oAuthLogin.QuickLoginSecret!,
                              true,
                              deviceProfileSnapshot
                          ).ConfigureAwait(false);
        }

        var isAccountPersisted = false;
        var isNewAccount       = false;

        if (loginResult.State == LoginState.Ok)
        {
            var existedBefore = accountService.FindAccount(loginResult.OAuthLogin?.InputUserID, resolvedLoginState.AccountType) != null;

            var accountToSave = await SaveAccountAsync(resolvedLoginState, resolvedDeviceProfile, pendingNewAccount, loginResult, deviceProfileSnapshot);

            if (accountToSave != null)
            {
                isAccountPersisted = true;
                isNewAccount       = !existedBefore;
            }
        }

        return new LoginWorkflowResult
        {
            GameLaunchContext  = new GameLaunchContext(loginResult, resolvedLoginState.Area, request.LoginAreas, resolvedLoginState.AccountType),
            IsAccountPersisted = isAccountPersisted,
            IsNewAccount       = isNewAccount
        };
    }

    private Task<LoginResult> LoginAsync
    (
        LoginWorkflowRequest  request,
        LoginType             type,
        LoginType             fallbackLoginType,
        string                username,
        string                secret,
        bool                  quickLoginEnabled,
        DeviceProfileSnapshot deviceProfile
    ) =>
        loginClient.LoginWithFallback
        (
            type,
            fallbackLoginType,
            requestLoginType => LoginRequest.Create
            (
                username,
                secret,
                quickLoginEnabled,
                deviceProfile,
                request.LoginCancellationTokenSource,
                qrBytes =>
                {
                    if (requestLoginType == LoginType.QRCode)
                        request.Interaction.ShowQRCode(qrBytes);
                },
                code =>
                {
                    if (requestLoginType == LoginType.Slide)
                        request.Interaction.ShowVerificationCode(code);
                },
                request.Interaction.ShowLoginMessage,
                request.Interaction.PromptTextInput,
                request.Interaction.PromptCaptchaInput
            ),
            request.LoginCancellationTokenSource.Token
        );

    private async Task<XIVAccount?> SaveAccountAsync
    (
        ResolvedLoginState    resolvedLoginState,
        ResolvedDeviceProfile resolvedDeviceProfile,
        XIVAccount?           pendingNewAccount,
        LoginResult           loginResult,
        DeviceProfileSnapshot deviceProfileSnapshot
    )
    {
        var oAuthLogin = loginResult.OAuthLogin;
        if (oAuthLogin == null)
            return null;

        var savedAccount = resolvedLoginState.SavedAccount;
        if (savedAccount != null &&
            !string.Equals(savedAccount.UserName, oAuthLogin.InputUserID, StringComparison.Ordinal))
            savedAccount = null;

        var deviceProfileAccount = pendingNewAccount ?? savedAccount;
        var accountToSave = new XIVAccount
        {
            QuickLoginEnabled                  = resolvedLoginState.RequestedLoginType == LoginType.WeGame || resolvedLoginState.QuickLoginEnabled,
            SdoLoginAccount                    = oAuthLogin.InputUserID,
            WeGameLoginAccount                 = oAuthLogin.InputUserID,
            AccountType                        = resolvedLoginState.AccountType,
            AreaName                           = resolvedLoginState.Area.AreaName,
            UserDefinedName                    = deviceProfileAccount?.UserDefinedName                    ?? null!,
            DeviceProfilePresetId              = deviceProfileAccount?.DeviceProfilePresetId              ?? string.Empty,
            DeviceProfileDynamicEnabled        = deviceProfileAccount?.DeviceProfileDynamicEnabled        ?? false,
            IsDeviceProfileRotation            = deviceProfileAccount?.IsDeviceProfileRotation            ?? true,
            DeviceProfileRotationDays          = deviceProfileAccount?.DeviceProfileRotationDays          ?? AccountService.DEFAULT_DEVICE_PROFILE_ROTATION_DAYS,
            DeviceProfileLastGeneratedUtcTicks = deviceProfileAccount?.DeviceProfileLastGeneratedUtcTicks ?? 0
        };

        AccountService.ApplyResolvedDeviceProfile(accountToSave, resolvedDeviceProfile);

        if (resolvedLoginState.QuickLoginEnabled && accountToSave.AccountType == XIVAccountType.Sdo)
        {
            if (!string.IsNullOrEmpty(oAuthLogin.QuickLoginSecret))
                accountToSave.SdoQuickLoginSecret = await credentialService.Encrypt(oAuthLogin.QuickLoginSecret) ?? string.Empty;

            if (resolvedLoginState.FinalLoginType == LoginType.Static)
                accountToSave.SdoPassword = await credentialService.Encrypt(resolvedLoginState.Secret) ?? string.Empty;
        }

        if (resolvedLoginState.FinalLoginType == LoginType.WeGame)
        {
            accountToSave.WeGameQuickLoginSecret = await credentialService.Encrypt(resolvedLoginState.Secret);
            Log.Information("[LoginWorkflow] WeGame 令牌已保存, 账号={Account}", accountToSave.WeGameLoginAccount);
        }

        accountToSave.GenerateID();

        if (accountToSave.QuickLoginEnabled &&
            oAuthLogin is { TGT: { Length: > 0 } tgt, Guid: { Length: > 0 } guid })
        {
            var session = new SavedLoginSession
            {
                AccountID     = accountToSave.ID,
                SndaID        = oAuthLogin.SndaID,
                TGT           = tgt,
                GUID          = guid,
                DeviceProfile = deviceProfileSnapshot
            };
            accountToSave.LoginSessionSecret = await credentialService.Encrypt(JsonSerializer.Serialize(session));
        }

        accountService.AddAccount(accountToSave);
        accountService.CurrentAccount = accountToSave;
        accountService.Save();
        await credentialService.CredProvider.ClearCache();
        return accountToSave;
    }

    private async Task<LoginWorkflowResult?> RestoreSavedSessionAsync
    (
        LoginWorkflowRequest request
    )
    {
        var account = accountService.FindAccount(request.Username, request.LoginType.ToAccountType());
        if (account is not { QuickLoginEnabled: true, LoginSessionSecret.Length: > 0 } ||
            credentialService.HasUnavailableSecrets(account))
            return null;

        try
        {
            var json = await credentialService.Decrypt(account.LoginSessionSecret);
            if (string.IsNullOrWhiteSpace(json))
                return null;

            var session       = JsonSerializer.Deserialize<SavedLoginSession>(json);
            var deviceProfile = accountService.ResolveDeviceProfile(account).Snapshot;

            if (session == null                                                         ||
                !string.Equals(session.AccountID, account.ID, StringComparison.Ordinal) ||
                string.IsNullOrWhiteSpace(session.SndaID)                               ||
                string.IsNullOrWhiteSpace(session.TGT)                                  ||
                string.IsNullOrWhiteSpace(session.GUID)                                 ||
                !deviceProfile.Equals(session.DeviceProfile))
            {
                account.LoginSessionSecret = null;
                accountService.Save(account);
                return null;
            }

            var cancellationToken = request.LoginCancellationTokenSource.Token;
            cancellationToken.ThrowIfCancellationRequested();
            var context = new LoginChannelContext(deviceProfile);
            var response = await context.GetJsonAsync
                           (
                               "fastLogin.json",
                               [$"tgt={Uri.EscapeDataString(session.TGT)}", $"guid={Uri.EscapeDataString(session.GUID)}"],
                               cancellationToken: cancellationToken
                           ).ConfigureAwait(false);
            if (response.ReturnCode != 0)
                throw new LoginException(response.ReturnCode, response.Data.FailReason);

            cancellationToken.ThrowIfCancellationRequested();

            if (!string.Equals(response.Data.SndaID, session.SndaID, StringComparison.Ordinal) ||
                string.IsNullOrWhiteSpace(response.Data.Tgt))
            {
                account.LoginSessionSecret = null;
                accountService.Save(account);
                return null;
            }

            session                    = session with { TGT = response.Data.Tgt };
            account.LoginSessionSecret = await credentialService.Encrypt(JsonSerializer.Serialize(session));
            accountService.Save(account);

            var loginResult = LoginChannelContext.BuildOkLoginResult
            (
                account.UserName,
                session.SndaID,
                null,
                null,
                request.LoginType,
                session.TGT,
                session.GUID,
                deviceProfile
            );
            Log.Information("[LoginWorkflow] 已恢复账号 {AccountID} 的登录会话", account.ID);
            return new LoginWorkflowResult
            {
                GameLaunchContext  = new GameLaunchContext(loginResult, request.CurrentArea, request.LoginAreas, account.AccountType),
                IsAccountPersisted = true,
                IsNewAccount       = false
            };
        }
        catch (Exception ex) when (ex is LoginException or JsonException)
        {
            account.LoginSessionSecret = null;
            accountService.Save(account);
            throw;
        }
        finally
        {
            await credentialService.CredProvider.ClearCache();
        }
    }
}
