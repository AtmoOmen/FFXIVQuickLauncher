using XIVLauncher.Accounts;
using XIVLauncher.Game;
using XIVLauncher.Login.Client;
using XIVLauncher.Login.Models;

namespace XIVLauncher.Login.Workflow;

internal sealed class NewAccountDeviceProfileCoordinator
(
    IAccountService       accountService,
    IDeviceProfileService deviceProfileService
)
{
    public DeviceProfilePreparation? Prepare(LoginWorkflowRequest request, ResolvedLoginState resolvedLoginState)
    {
        if (request.IsTemporaryAccount)
        {
            var temporaryDeviceProfile = accountService.ResolveDeviceProfile(resolvedLoginState.Username, resolvedLoginState.AccountType);
            return new DeviceProfilePreparation
            (
                temporaryDeviceProfile,
                null,
                false,
                false
            );
        }

        var requiresNewAccountDeviceProfileSetup    = request.RequireDeviceProfileSetupForNewLogin && resolvedLoginState.SavedAccount       == null;
        var shouldRequestTemporaryQuickLoginSession = requiresNewAccountDeviceProfileSetup         && resolvedLoginState.RequestedLoginType == LoginType.QRCode;
        var loginQuickLoginEnabled                  = resolvedLoginState.QuickLoginEnabled || shouldRequestTemporaryQuickLoginSession;

        if (resolvedLoginState.RequestedLoginType == LoginType.QRCode && request.RequireDeviceProfileSetupForQRCodeLogin)
            return PrepareForQRCodeLogin(request, resolvedLoginState, loginQuickLoginEnabled);

        if (!requiresNewAccountDeviceProfileSetup || resolvedLoginState.RequestedLoginType == LoginType.QRCode)
        {
            var resolvedDeviceProfile = accountService.ResolveDeviceProfile(resolvedLoginState.Username, resolvedLoginState.AccountType);
            return new DeviceProfilePreparation
            (
                resolvedDeviceProfile,
                null,
                requiresNewAccountDeviceProfileSetup,
                loginQuickLoginEnabled
            );
        }

        var pendingNewAccount = CreatePendingNewAccount
        (
            resolvedLoginState.Username,
            resolvedLoginState.AccountType
        );

        switch (request.Interaction.PromptNewAccountDeviceProfileChoice())
        {
            case NewAccountDeviceProfileChoice.UseShared:
                return new DeviceProfilePreparation
                (
                    accountService.ResolveDeviceProfile(pendingNewAccount),
                    pendingNewAccount,
                    true,
                    loginQuickLoginEnabled
                );

            case NewAccountDeviceProfileChoice.ConfigurePerAccount:
            {
                var configuredNewAccount = CreateIndependentDeviceProfileDraft(pendingNewAccount);

                if (!request.Interaction.ConfigureTemporaryAccountDeviceProfile(configuredNewAccount, deviceProfileService))
                {
                    SavePendingNewAccountWithoutSecrets(pendingNewAccount);
                    return null;
                }

                return new DeviceProfilePreparation
                (
                    accountService.ResolveDeviceProfile(configuredNewAccount),
                    configuredNewAccount,
                    true,
                    loginQuickLoginEnabled
                );
            }

            default:
                return null;
        }
    }

    private DeviceProfilePreparation? PrepareForQRCodeLogin(LoginWorkflowRequest request, ResolvedLoginState resolvedLoginState, bool loginQuickLoginEnabled)
    {
        var pendingNewAccount = CreatePendingNewAccount
        (
            resolvedLoginState.Username,
            resolvedLoginState.AccountType
        );

        switch (request.Interaction.PromptQRCodeDeviceProfileChoice())
        {
            case NewAccountDeviceProfileChoice.UseShared:
                return new DeviceProfilePreparation
                (
                    accountService.ResolveDeviceProfile(pendingNewAccount),
                    pendingNewAccount,
                    false,
                    loginQuickLoginEnabled
                );

            case NewAccountDeviceProfileChoice.ConfigurePerAccount:
            {
                var configuredNewAccount = CreateIndependentDeviceProfileDraft(pendingNewAccount);

                if (!request.Interaction.ConfigureTemporaryAccountDeviceProfile(configuredNewAccount, deviceProfileService))
                    return null;

                return new DeviceProfilePreparation
                (
                    accountService.ResolveDeviceProfile(configuredNewAccount),
                    configuredNewAccount,
                    false,
                    loginQuickLoginEnabled
                );
            }

            default:
                return null;
        }
    }

    public PostQrDeviceProfileResult? ApplyAfterQrLogin
        (LoginWorkflowRequest request, DeviceProfilePreparation preparation, ResolvedLoginState resolvedLoginState, LoginResult loginResult)
    {
        if (!preparation.RequiresNewAccountDeviceProfileSetup         ||
            resolvedLoginState.RequestedLoginType != LoginType.QRCode ||
            loginResult.State                     != LoginState.Ok    ||
            loginResult.OAuthLogin                == null)
            return new PostQrDeviceProfileResult(loginResult, preparation.ResolvedDeviceProfile, preparation.PendingNewAccount);

        var oAuthLogin = loginResult.OAuthLogin;
        var pendingNewAccount = preparation.PendingNewAccount ??
                                CreatePendingNewAccount(oAuthLogin.InputUserID, resolvedLoginState.AccountType);

        switch (request.Interaction.PromptNewAccountDeviceProfileChoice())
        {
            case NewAccountDeviceProfileChoice.UseShared:
                return new PostQrDeviceProfileResult(loginResult, accountService.ResolveDeviceProfile(pendingNewAccount), pendingNewAccount);

            case NewAccountDeviceProfileChoice.ConfigurePerAccount:
            {
                var configuredNewAccount = CreateIndependentDeviceProfileDraft(pendingNewAccount);

                if (!request.Interaction.ConfigureTemporaryAccountDeviceProfile(configuredNewAccount, deviceProfileService))
                {
                    SavePendingNewAccountWithoutSecrets(pendingNewAccount);
                    return null;
                }

                if (string.IsNullOrWhiteSpace(oAuthLogin.QuickLoginSecret))
                {
                    request.Interaction.ShowError("首次扫码登录未能获取可用于设备信息重登的会话密钥，本次无法继续启动游戏");
                    return null;
                }

                return new PostQrDeviceProfileResult(loginResult, accountService.ResolveDeviceProfile(configuredNewAccount), configuredNewAccount);
            }

            default:
                return null;
        }
    }

    private static XIVAccount CreatePendingNewAccount(string loginAccount, XIVAccountType accountType) =>
        new()
        {
            SdoLoginAccount             = loginAccount,
            WeGameLoginAccount          = loginAccount,
            AccountType                 = accountType,
            DeviceProfilePresetID       = string.Empty,
            DeviceProfileDynamicEnabled = false,
            IsDeviceProfileRotation     = true,
            DeviceProfileRotationDays   = AccountService.DEFAULT_DEVICE_PROFILE_ROTATION_DAYS
        };

    private static XIVAccount CreateIndependentDeviceProfileDraft(XIVAccount account) =>
        new()
        {
            SdoLoginAccount                    = account.SdoLoginAccount,
            WeGameLoginAccount                 = account.WeGameLoginAccount,
            AccountType                        = account.AccountType,
            UserDefinedName                    = account.UserDefinedName,
            DeviceProfilePresetID              = account.DeviceProfilePresetID,
            DeviceProfileDynamicEnabled        = true,
            IsDeviceProfileRotation            = account.IsDeviceProfileRotation,
            DeviceProfileRotationDays          = account.DeviceProfileRotationDays,
            DeviceProfileLastGeneratedUTCTicks = account.DeviceProfileLastGeneratedUTCTicks
        };

    private void SavePendingNewAccountWithoutSecrets(XIVAccount account)
    {
        account.QuickLoginEnabled      = false;
        account.SdoQuickLoginSecret    = string.Empty;
        account.WeGameQuickLoginSecret = null;
        account.SdoPassword            = string.Empty;
        account.GenerateID();
        accountService.AddAccount(account);
        accountService.CurrentAccount = account;
        accountService.Save();
    }
}

internal sealed record DeviceProfilePreparation
(
    ResolvedDeviceProfile ResolvedDeviceProfile,
    XIVAccount?           PendingNewAccount,
    bool                  RequiresNewAccountDeviceProfileSetup,
    bool                  LoginQuickLoginEnabled
);

internal sealed record PostQrDeviceProfileResult
(
    LoginResult           LoginResult,
    ResolvedDeviceProfile ResolvedDeviceProfile,
    XIVAccount?           PendingNewAccount
);
