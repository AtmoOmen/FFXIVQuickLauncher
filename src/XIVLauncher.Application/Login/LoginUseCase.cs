using System.Net;
using Serilog;
using XIVLauncher.Accounts;
using XIVLauncher.Application.GameClientFiles;
using XIVLauncher.Core;
using XIVLauncher.Game;
using XIVLauncher.Game.Exceptions;
using XIVLauncher.GamePatch.Models;
using XIVLauncher.Login.Exceptions;
using XIVLauncher.Login.Models;
using XIVLauncher.Login.Workflow;
using XIVLauncher.Settings;

namespace XIVLauncher.Application.Login;

public sealed class LoginUseCase
(
    AppPaths              appPaths,
    ISettingsStore        settingsStore,
    IAccountService       accountService,
    LoginWorkflowService  loginWorkflowService,
    GameClientFileUseCase gameClientFileUseCase,
    ILoginPresenter       presenter
) : ILoginUseCase
{
    private const string PRESUDO_PASSWORD = "********假的密码********";

    private CancellationTokenSource? loginCancelSource;
    private bool                     isLoginCanceledByUser;
    private LoginFlowCard?           loginCardAfterCompletion;
    private bool                     isWeGameRetryingAfterThirdPartyFailure;
    private GameClientFileTaskKind?  pendingGameClientFileTask;

    /// <summary>
    ///     当前登录流程的取消令牌, 供启动游戏流程使用。
    /// </summary>
    public CancellationToken LoginCancellationToken
    {
        get
        {
            var cancelSource = loginCancelSource;

            if (cancelSource == null)
                return CancellationToken.None;

            try
            {
                return cancelSource.Token;
            }
            catch (ObjectDisposedException)
            {
                // ignored
                return CancellationToken.None;
            }
        }
    }

    public async Task StartLoginAsync
    (
        LoginRequest request
    )
    {
        ArgumentNullException.ThrowIfNull(request);

        var startTaskSource = new TaskCompletionSource<Task>(TaskCreationOptions.RunContinuationsAsynchronously);

        presenter.Invoke
        (() =>
            {
                try
                {
                    startTaskSource.TrySetResult(StartLoginOnUIThread(request));
                }
                catch (Exception ex)
                {
                    startTaskSource.TrySetException(ex);
                }
            }
        );

        var runTask = await startTaskSource.Task.ConfigureAwait(false);
        await runTask.ConfigureAwait(false);
    }

    public void CancelLogin()
    {
        var cancelSource = loginCancelSource;

        if (cancelSource == null)
            return;

        Log.Information("[LoginUseCase] 取消登录");
        isLoginCanceledByUser = true;

        try
        {
            if (!cancelSource.IsCancellationRequested)
                cancelSource.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // ignored
        }
    }

    public async Task HandleGameClientFileTaskAsync
    (
        GameClientFileTaskKind kind
    )
    {
        var isLoggingIn = false;
        presenter.Invoke(() => isLoggingIn = presenter.IsLoggingIn);

        if (isLoggingIn)
            return;

        if (!await presenter.ConfirmGameClientFileTaskAsync(kind).ConfigureAwait(false))
            return;

        var canStart    = false;
        var accountType = XIVAccountType.Sdo;

        presenter.Invoke
        (() =>
            {
                if (presenter.IsLoggingIn)
                    return;

                canStart              = true;
                presenter.IsLoggingIn = true;
                presenter.IsEnabled   = false;
                accountType = presenter.CurrentGameLaunchContext?.AccountType ??
                              presenter.SelectedLoginType.ToAccountType(accountService.CurrentAccount?.AccountType ?? XIVAccountType.Sdo);
            }
        );

        if (!canStart)
            return;

        GameClientFileTaskResult result;

        try
        {
            result = await gameClientFileUseCase.RunAsync(kind, accountType, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            presenter.Invoke
            (() =>
                {
                    presenter.IsLoggingIn = false;
                    presenter.IsEnabled   = true;
                    presenter.RefreshGameVersion();
                    presenter.Activate();
                }
            );
        }

        if (!result.ShouldLaunchGame)
            return;

        LoginRequest? launchRequest = null;
        presenter.Invoke(() => launchRequest = CreatePresenterLoginRequest(presenter.SelectedLoginType, LoginAfterAction.Start));

        if (launchRequest != null)
            await StartLoginAsync(launchRequest).ConfigureAwait(false);
    }

    public void RefreshQrCode()
    {
        LoginRequest? request = null;

        presenter.Invoke
        (() =>
            {
                if (presenter.IsLoggingIn)
                    return;

                loginCardAfterCompletion = LoginFlowCard.MainPage;
                request                  = CreatePresenterLoginRequest(LoginType.QRCode, LoginAfterAction.Start);
            }
        );

        if (request != null)
            _ = StartLoginAsync(request);
    }

    public void HandleLoginAction
    (
        LoginAfterAction action
    )
    {
        LoginRequest? request = null;

        presenter.Invoke
        (() =>
            {
                if (presenter.IsLoggingIn)
                    return;

                if (action == LoginAfterAction.Start)
                    presenter.ClearLoginMessage();

                request = CreatePresenterLoginRequest(presenter.SelectedLoginType, action);
            }
        );

        if (request != null)
            _ = StartLoginAsync(request);
    }

    private Task StartLoginOnUIThread
    (
        LoginRequest request
    )
    {
        if (presenter.IsLoggingIn)
            return Task.CompletedTask;

        Log.Information("[LoginUseCase] 尝试开始登录");

        presenter.IsLoggingIn                  = true;
        presenter.IsEnabled                    = false;
        isLoginCanceledByUser                  = false;
        isWeGameRetryingAfterThirdPartyFailure = false;
        pendingGameClientFileTask              = null;
        presenter.ResetQrCodeExpired();

        loginCancelSource?.Dispose();
        var cancellationSource = new CancellationTokenSource();

        if (request.IsAutomaticLogin)
            cancellationSource.CancelAfter(TimeSpan.FromSeconds(15));

        loginCancelSource = cancellationSource;

        var currentCard = loginCardAfterCompletion ?? presenter.CurrentCard;
        loginCardAfterCompletion = null;

        if (!request.IsAutomaticLogin)
        {
            var targetCard = request.LoginType == LoginType.QRCode ?
                                 LoginFlowCard.ScanQRCode :
                                 LoginFlowCard.Logining;
            presenter.SwitchCard(targetCard);
        }

        return Task.Run
        (
            () => RunLoginAsync(request, currentCard, cancellationSource),
            CancellationToken.None
        );
    }

    private async Task RunLoginAsync
    (
        LoginRequest            request,
        LoginFlowCard           currentCard,
        CancellationTokenSource cancellationSource
    )
    {
        GameClientFileTaskKind? nextGameClientFileTask = null;

        try
        {
            await LoginAsync(request, cancellationSource).ConfigureAwait(false);
        }
        catch (Exception ex) when (request.IsAutomaticLogin)
        {
            Log.Warning(ex, "[LoginUseCase] 自动登录未完成，等待手动登录");
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[LoginUseCase] 登录流程发生未预期异常");

            var message = string.IsNullOrWhiteSpace(ex.Message) ?
                              "XIVLauncher 发生错误，请稍后重试。若持续发生，请上报反馈。" :
                              $"XIVLauncher 发生错误，请稍后重试。若持续发生，请上报反馈。\n{ex.Message}";

            await presenter.ShowMessageAsync
            (
                new LoginPresentationRequest("XIVLauncherCN (Soil)", message),
                LoginMessageKind.Error,
                LoginFailureSeverity.Unexpected
            ).ConfigureAwait(false);
        }
        finally
        {
            presenter.Invoke
            (() =>
                {
                    if (!ReferenceEquals(loginCancelSource, cancellationSource))
                        return;

                    loginCancelSource = null;
                    cancellationSource.Dispose();

                    var nextCard = loginCardAfterCompletion ?? currentCard;
                    loginCardAfterCompletion = null;
                    presenter.SwitchCard(nextCard);

                    presenter.IsLoggingIn = false;
                    presenter.IsEnabled   = true;
                    presenter.OnLoginFlowCompleted();

                    if (!request.IsAutomaticLogin)
                        presenter.Activate();

                    nextGameClientFileTask    = pendingGameClientFileTask;
                    pendingGameClientFileTask = null;
                }
            );
        }

        if (nextGameClientFileTask.HasValue)
            _ = HandleGameClientFileTaskAsync(nextGameClientFileTask.Value);
    }

    private async Task LoginAsync
    (
        LoginRequest            request,
        CancellationTokenSource cancellationSource
    )
    {
        if (isLoginCanceledByUser)
            return;

        if (!await TryResolvePatchPathAsync(request.IsAutomaticLogin).ConfigureAwait(false))
            return;

        LoginArea?  currentArea = null;
        LoginArea[] loginAreas  = [];
        var         isFastLogin = false;

        presenter.Invoke
        (() =>
            {
                currentArea = presenter.CurrentArea;
                loginAreas  = presenter.LoginAreas;
                isFastLogin = presenter.IsFastLogin;
            }
        );

        if (currentArea is null or { AreaID: "-1" })
        {
            if (request.IsAutomaticLogin)
                return;

            await presenter.ShowMessageAsync
            (
                new LoginPresentationRequest("XIVLauncherCN (Soil)", "获取服务器信息失败, 无法登录"),
                LoginMessageKind.Error,
                LoginFailureSeverity.Recoverable
            ).ConfigureAwait(false);

            return;
        }

        settingsStore.Update(settings => settings.Game.FastLogin = isFastLogin);

        var resolvedPassword = string.Empty;

        if (!string.IsNullOrEmpty(request.Password))
        {
            if (request.Password != PRESUDO_PASSWORD)
                resolvedPassword = request.Password.Trim();
        }

        var loginSettings = settingsStore.Settings.Login;
        var loginRequest = new LoginWorkflowRequest
        {
            IsAutomaticLogin                        = request.IsAutomaticLogin,
            LoginType                               = request.LoginType,
            Username                                = request.Username,
            Password                                = resolvedPassword,
            QuickLoginEnabled                       = request.QuickLoginEnabled,
            ForceWeGameTokenRecapture               = request is { LoginType: LoginType.WeGame, ReadWeGameInfo: true },
            Action                                  = request.Action,
            CurrentArea                             = currentArea,
            LoginAreas                              = loginAreas,
            LoginCancellationTokenSource            = cancellationSource,
            Interaction                             = presenter.CreateWorkflowInteraction(),
            RequireDeviceProfileSetupForNewLogin    = loginSettings.RequireDeviceProfileSetupForNewLogin,
            RequireDeviceProfileSetupForQRCodeLogin = loginSettings.RequireDeviceProfileSetupForQRCodeLogin
        };

        LoginWorkflowResult? workflowResult;

        try
        {
            workflowResult = await loginWorkflowService.ExecuteAsync(loginRequest).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            if (request.IsAutomaticLogin)
            {
                Log.Warning(ex, "[LoginUseCase] 恢复登录会话失败，等待手动登录");
                return;
            }

            await HandleLoginWorkflowExceptionAsync
            (
                ex,
                request.LoginType,
                request.Username,
                request.Action,
                cancellationSource
            ).ConfigureAwait(false);

            return;
        }

        if (workflowResult == null)
            return;

        if (workflowResult.IsAccountPersisted)
        {
            var currentAccountID = accountService.CurrentAccountID;
            var displayName      = accountService.CurrentAccount?.DisplayName;

            presenter.Invoke
            (() =>
                {
                    presenter.RefreshAccountSwitcher(currentAccountID);

                    if (workflowResult.IsNewAccount)
                        presenter.ShowSnackbar($"新账号已保存: {displayName}");
                }
            );
        }

        var gameLaunchContext = workflowResult.GameLaunchContext;
        presenter.Invoke(() => presenter.CurrentGameLaunchContext = gameLaunchContext);

        var oauthLogin = gameLaunchContext.LoginResult.OAuthLogin;

        Log.Information
        (
            "[LoginUseCase] 登录结果: {State} {Playable}",
            gameLaunchContext.LoginResult.State,
            oauthLogin?.Playable
        );

        if (await ProcessLoginResultAsync(gameLaunchContext).ConfigureAwait(false))
        {
            if (!request.IsAutomaticLogin)
                presenter.Invoke(presenter.Activate);
        }
    }

    private async Task HandleLoginWorkflowExceptionAsync
    (
        Exception               ex,
        LoginType               loginType,
        string                  username,
        LoginAfterAction        action,
        CancellationTokenSource cancellationSource
    )
    {
        Log.Error(ex, "[LoginUseCase] 尝试登录至游戏失败");

        var    severity = LoginFailureSeverity.Recoverable;
        string errorMessage;

        switch (ex)
        {
            case OperationCanceledException when IsLoginCancellationRequested():
                Log.Information("[LoginUseCase] 用户取消了登录操作, 正常返回");
                return;

            case LoginException loginException:
                await HandleLoginExceptionAsync(loginException, loginType, username, action, cancellationSource).ConfigureAwait(false);
                return;

            case IOException:
                errorMessage = "搜寻游戏文件失败, 游戏路径可能设置错误";
                break;

            case InvalidVersionFilesException:
                errorMessage = "从游戏文件中读取版本信息失败, 可能需要重新安装或修复游戏文件";
                break;

            case UnsupportedGameVersionException:
            case InvalidDataException when ex.Message.Contains("当前游戏数据版本", StringComparison.Ordinal):
            {
                var accountType = loginType.ToAccountType(accountService.CurrentAccount?.AccountType ?? XIVAccountType.Sdo);

                if (Repository.Ffxiv.IsBaseVer(settingsStore.Settings.Game.GetGamePath(accountType)))
                {
                    pendingGameClientFileTask = GameClientFileTaskKind.FreshInstall;
                    return;
                }

                errorMessage = "无法确认当前游戏版本, 请先运行游戏文件修复后重试";
                break;
            }

            case OAuthLoginException { OAuthErrorMessage: "二维码不存在或已过期，请重试" } when loginType == LoginType.QRCode:
                Log.Information("[LoginUseCase] 二维码已过期，等待手动刷新");
                presenter.Invoke(presenter.SetQrCodeExpired);
                loginCardAfterCompletion = LoginFlowCard.ScanQRCode;
                return;

            case OAuthLoginException oauthLoginException:
            {
                presenter.Invoke(() => presenter.SetLoginMessage(string.Empty));

                errorMessage = string.IsNullOrWhiteSpace(oauthLoginException.OAuthErrorMessage) ?
                                   "登录账号失败, 请检查用户名和密码" :
                                   oauthLoginException.OAuthErrorMessage
                                                      .Replace(@"\r\n", "\n")
                                                      .Replace("\r\n",  "\n");
                break;
            }

            case HttpRequestException or TaskCanceledException or WebException:
                errorMessage = "连接游戏服务器失败, 请稍后重试";
                break;

            case InvalidResponseException invalidResponseException:
                Log.Error(invalidResponseException, "[LoginUseCase] 游戏服务器返回无效响应: {Document}", invalidResponseException.Document);
                errorMessage = "服务器返回无效响应, 请稍后重试";
                break;

            default:
                severity = LoginFailureSeverity.Unexpected;
                errorMessage = string.IsNullOrWhiteSpace(ex.Message) ?
                                   "请检查登录信息, 并在稍后重试" :
                                   $"请检查登录信息, 并在稍后重试\n\n{ex.Message}";
                break;
        }

        await presenter.ShowMessageAsync
        (
            new LoginPresentationRequest("登录异常", errorMessage),
            LoginMessageKind.Error,
            severity
        ).ConfigureAwait(false);
    }

    private async Task HandleLoginExceptionAsync
    (
        LoginException          loginException,
        LoginType               loginType,
        string                  username,
        LoginAfterAction        action,
        CancellationTokenSource cancellationSource
    )
    {
        if (IsLoginCancellationRequested())
        {
            Log.Information("[LoginUseCase] 手动取消登录");
            return;
        }

        switch (loginType)
        {
            case LoginType.WeGame when loginException.ErrorCode == (int)LoginExceptionCode.ThirdPartyVerificationFailed:
            {
                Log.Information("[LoginUseCase] WeGame 第三方验证失败, 清除 token 后重新抓包");

                if (isWeGameRetryingAfterThirdPartyFailure)
                {
                    Log.Warning("[LoginUseCase] WeGame 重试抓包后仍验证失败, 不再继续重试");
                    isWeGameRetryingAfterThirdPartyFailure = false;
                }
                else
                {
                    isWeGameRetryingAfterThirdPartyFailure = true;

                    var retryRequest = new LoginRequest
                    {
                        LoginType         = loginType,
                        Username          = username,
                        Password          = string.Empty,
                        QuickLoginEnabled = false,
                        ReadWeGameInfo    = true,
                        Action            = action,
                        IsAutomaticLogin  = false
                    };

                    await LoginAsync(retryRequest, cancellationSource).ConfigureAwait(false);
                    return;
                }

                break;
            }

            case LoginType.QRCode when loginException.Message == "二维码不存在或已过期，请重试":
                Log.Information("[LoginUseCase] 二维码已过期，等待手动刷新");
                presenter.Invoke(presenter.SetQrCodeExpired);
                loginCardAfterCompletion = LoginFlowCard.ScanQRCode;
                return;
        }

        if (loginException.ErrorCode is (int)LoginExceptionCode.CaptchaVerificationCanceled or (int)LoginExceptionCode.SafePhoneVerificationCanceled)
        {
            Log.Information("[LoginUseCase] 用户主动取消登录验证流程: {ErrorCode}", loginException.ErrorCode);
            return;
        }

        if (loginException.RemoveQuickLoginSecret)
        {
            Log.Information("[LoginUseCase] 快速登录失败, 清除 SessionKey: {Username}", username);
            var account = accountService.Accounts.FirstOrDefault(x => x.UserName == username);

            if (account != null)
            {
                account.SdoQuickLoginSecret = string.Empty;
                accountService.Save(account);
            }
        }

        await presenter.ShowMessageAsync
        (
            new LoginPresentationRequest("登录异常", $"错误: {loginException.Message}\n({loginException.ErrorCode})"),
            LoginMessageKind.Question,
            LoginFailureSeverity.Informational
        ).ConfigureAwait(false);
    }

    /// <summary>
    ///     处理登录结果: 检查状态, 若 Ok 则进入 Dashboard。
    /// </summary>
    private async Task<bool> ProcessLoginResultAsync
    (
        GameLaunchContext gameLaunchContext
    )
    {
        var loginResult = gameLaunchContext.LoginResult;

        switch (loginResult.State)
        {
            case LoginState.NoService:
                await presenter.ShowMessageAsync
                (
                    new LoginPresentationRequest("XIVLauncherCN (Soil)", "该账号无游戏游玩权限, 请检查当前账号状态"),
                    LoginMessageKind.Error,
                    LoginFailureSeverity.Informational
                ).ConfigureAwait(false);

                return false;

            case LoginState.NoTerms:
                await presenter.ShowMessageAsync
                (
                    new LoginPresentationRequest("XIVLauncherCN (Soil)", "该账号尚未接受游玩使用条款, 请前往官方启动器进行相关操作"),
                    LoginMessageKind.Error,
                    LoginFailureSeverity.Recoverable
                ).ConfigureAwait(false);

                return false;

            case LoginState.NeedsPatchBoot:
                await presenter.ShowMessageAsync
                (
                    new LoginPresentationRequest("XIVLauncherCN (Soil)", "部分游戏文件损坏, 当前无法更新与启动游戏, 请重新安装游戏"),
                    LoginMessageKind.Error,
                    LoginFailureSeverity.Recoverable
                ).ConfigureAwait(false);

                return false;

            case LoginState.NeedRetry:
                Log.Error("loginResult.State == NeedRetry");
                await presenter.ShowMessageAsync
                (
                    new LoginPresentationRequest("XIVLauncherCN (Soil)", "登录失败, 建议尝试重新扫码登录"),
                    LoginMessageKind.Information,
                    LoginFailureSeverity.Informational
                ).ConfigureAwait(false);

                return false;
        }

        if (loginResult.State != LoginState.Ok)
        {
            Log.Error("[LoginUseCase] 登录结果状态异常: {State}", loginResult.State);

            await presenter.ShowMessageAsync
            (
                new LoginPresentationRequest
                (
                    "XIVLauncherCN (Soil)",
                    $"发生了不可能发生的事情\n\nProcessLoginResult: loginResult.State should have been Launcher.LoginState.Ok (Actual: {loginResult.State})"
                ),
                LoginMessageKind.Error,
                LoginFailureSeverity.Unexpected
            ).ConfigureAwait(false);

            return false;
        }

        // 防止 StartLogin 的 finally 块切回 MainPage
        loginCardAfterCompletion = LoginFlowCard.Dashboard;
        presenter.Invoke
        (() =>
            {
                presenter.UpdateDashboard(loginResult);
                presenter.SwitchCard(LoginFlowCard.Dashboard);
            }
        );

        return true;
    }

    private async Task<bool> TryResolvePatchPathAsync
    (
        bool isAutomaticLogin
    )
    {
        try
        {
            settingsStore.Update
            (settings => settings.Game.PatchPath = AppPaths.ResolvePatchPath(settings.Game.PatchPath, appPaths.RoamingPath)
            );
            return true;
        }
        catch (Exception ex)
        {
            if (isAutomaticLogin)
            {
                Log.Warning(ex, "[LoginUseCase] 自动登录时解析更新文件路径失败");
                return false;
            }

            Log.Error(ex, "[LoginUseCase] 解析更新文件路径失败");

            var message = string.IsNullOrWhiteSpace(ex.Message) ?
                              "解析更新文件路径失败" :
                              $"解析更新文件路径失败\n\n{ex.Message}";

            await presenter.ShowMessageAsync
            (
                new LoginPresentationRequest("XIVLauncherCN (Soil)", message),
                LoginMessageKind.Error,
                LoginFailureSeverity.Unexpected
            ).ConfigureAwait(false);

            return false;
        }
    }

    private LoginRequest CreatePresenterLoginRequest
    (
        LoginType        loginType,
        LoginAfterAction action
    ) =>
        new()
        {
            LoginType         = loginType,
            Username          = presenter.Username,
            Password          = presenter.Password,
            QuickLoginEnabled = presenter.IsFastLogin,
            ReadWeGameInfo    = presenter.IsReadWeGameInfo,
            Action            = action
        };

    private bool IsLoginCancellationRequested()
    {
        if (isLoginCanceledByUser)
            return true;

        var cancelSource = loginCancelSource;

        if (cancelSource == null)
            return false;

        try
        {
            return cancelSource.IsCancellationRequested;
        }
        catch (ObjectDisposedException)
        {
            // ignored
            return false;
        }
    }
}
