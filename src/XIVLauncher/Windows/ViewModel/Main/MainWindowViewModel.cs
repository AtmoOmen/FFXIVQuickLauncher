using System.ComponentModel;
using System.Diagnostics;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Serilog;
using XIVLauncher.Accounts;
using XIVLauncher.Accounts.Cred;
using XIVLauncher.Application.Diagnostics;
using XIVLauncher.Application.GameClientFiles;
using XIVLauncher.Application.GameLaunch;
using XIVLauncher.Application.Login;
using XIVLauncher.Application.News;
using XIVLauncher.Core;
using XIVLauncher.Core.Constants;
using XIVLauncher.Game;
using XIVLauncher.Login.Client;
using XIVLauncher.Login.Exceptions;
using XIVLauncher.Login.Models;
using XIVLauncher.Login.Session;
using XIVLauncher.Login.Workflow;
using XIVLauncher.Settings;
using XIVLauncher.Startup;
using XIVLauncher.Themes;
using XIVLauncher.Windows.Dialogs;
using XIVLauncher.Windows.Presenters;
using XIVLauncher.Windows.Services;
using XIVLauncher.Windows.ViewModel.Main.Models;
using XIVLauncher.Windows.ViewModel.Main.Services;
using WpfApplication = System.Windows.Application;
using LoginRequest = XIVLauncher.Application.Login.LoginRequest;

namespace XIVLauncher.Windows.ViewModel.Main;

internal partial class MainWindowViewModel : ObservableObject
{
    private const int CURRENT_VERSION_LEVEL = 2;

    private const string PRESUDO_PASSWORD = "********假的密码********";

    private readonly IAccountService        accountService;
    private readonly ICredentialService     credentialService;
    private readonly IDiagnosticsService    diagnosticsService;
    private readonly IDialogService         dialogService;
    private readonly IExternalLaunchService externalLaunchService;
    private readonly IGameLaunchUseCase     gameLaunchUseCase;
    private readonly ILoginSessionService   loginSessionService;
    private readonly ILoginUseCase          loginUseCase;
    private readonly WPFLoginPresenter      loginPresenter;
    private readonly ISettingsStore         settingsStore;
    private readonly StartupContext         startupContext;

    private LoginCardType injectModeSourceCard = LoginCardType.MainPage;
    private bool          isInitializingTheme;
    private bool          isSyncingCustomAccent;
    private bool          hasPendingCustomAccentSave;

    public MainWindowViewModel
    (
        AppPaths                 appPaths,
        StartupContext           startupContext,
        ISettingsStore           settingsStore,
        IAccountService          accountService,
        ICredentialService       credentialService,
        IDiagnosticsService      diagnosticsService,
        ILoginSessionService     loginSessionService,
        ILoginUseCase            loginUseCase,
        WPFLoginPresenter        loginPresenter,
        IGameLaunchUseCase       gameLaunchUseCase,
        WPFGameLaunchPresenter   gameLaunchPresenter,
        GameInjectionUseCase     gameInjectionUseCase,
        CompanionAppCoordinator  companionAppCoordinator,
        GameUpdateMonitorService gameUpdateMonitorService,
        INewsService             newsService,
        IDialogService           dialogService,
        IExternalLaunchService   externalLaunchService,
        IShortcutService         shortcutService,
        IUIDispatcher            dispatcher,
        SettingsWindowViewModel  settings,
        DalamudStatusViewModel   dalamudStatus
    )
    {
        this.startupContext        = startupContext;
        this.settingsStore         = settingsStore;
        this.accountService        = accountService;
        this.credentialService     = credentialService;
        this.diagnosticsService    = diagnosticsService;
        this.loginSessionService   = loginSessionService;
        this.loginUseCase          = loginUseCase;
        this.loginPresenter        = loginPresenter;
        this.gameLaunchUseCase     = gameLaunchUseCase;
        this.dialogService         = dialogService;
        this.externalLaunchService = externalLaunchService;

        Settings          = settings;
        DalamudStatus     = dalamudStatus;
        News              = newsService;
        GameUpdateMonitor = gameUpdateMonitorService;

        LoginPage = new LoginPageViewModel
        (
            settingsStore,
            accountService,
            () => IsLoggingIn || IsLaunchingGame,
            (_, action) => loginUseCase.HandleLoginAction(action),
            loginUseCase.HandleGameClientFileTaskAsync,
            loginUseCase.CancelLogin,
            _ => loginUseCase.RefreshQrCode(),
            () => SwitchCard(LoginCardType.InjectMode),
            () => SwitchCard(LoginCardType.MainPage),
            FakeStartGame
        );

        InjectPage = new InjectPageViewModel
        (
            dispatcher,
            dialogService,
            gameInjectionUseCase,
            companionAppCoordinator,
            settingsStore,
            settings,
            () => IsLoggingIn || IsLaunchingGame,
            ShowLoadingDialog,
            HideLoadingDialog,
            ActivateLauncher,
            () => SwitchCard(injectModeSourceCard)
        );

        AccountSwitcher = new AccountSwitcherViewModel
        (
            accountService,
            dialogService,
            shortcutService,
            appPaths
        );
        AccountSwitcher.AccountRemoved += OnAccountRemoved;

        DashboardPage = new DashboardViewModel
        (
            () => IsLoggingIn || IsLaunchingGame,
            HandleStartGameFromDashboard,
            HandleSwitchAccount,
            HandleOpenDeviceProfile,
            HandleOpenAccountProfile,
            HandleOpenAuthenticatedSiteAsync
        );

        loginPresenter.Host      = this;
        gameLaunchPresenter.Host = this;

        GameUpdateMonitor.AccountTypeProvider       =  ResolveAccountType;
        GameUpdateMonitor.ShouldRunPeriodicCheck    =  () => IsWindowActive?.Invoke() == true && CurrentGameLaunchContext != null;
        GameUpdateMonitor.UpdateAvailabilityChanged += OnGameUpdateAvailabilityChanged;

        LoginPage.RefreshCommandStates();
        InjectPage.RefreshCommandStates();
        DalamudStatus.RefreshStatus();

        settings.SettingsSaved += (_, _) =>
        {
            InjectPage.ReloadSettings();
            DalamudStatus.RefreshCommandState();
        };
        settings.SettingsSaved += (_, _) => News.RefreshNow();

        InitializeThemeSelection();
    }

    public SettingsWindowViewModel Settings { get; }

    public LoginPageViewModel LoginPage { get; }

    public InjectPageViewModel InjectPage { get; }

    public DashboardViewModel DashboardPage { get; }

    public AccountSwitcherViewModel AccountSwitcher { get; }

    public DalamudStatusViewModel DalamudStatus { get; }

    public INewsService News { get; }

    public GameUpdateMonitorService GameUpdateMonitor { get; }

    public GameLaunchContext? CurrentGameLaunchContext { get; set; }

    public Func<ILoginWorkflowUI>? WorkflowInteractionFactory { get; set; }

    public Func<bool>? IsWindowActive { get; set; }

    public event Action?         ActivateRequested;
    public event Action?         HideRequested;
    public event Action<string>? SnackbarRequested;
    public event Action<string>? LoginPasswordDisplayRequested;

    public LoginCardType CurrentLoginCard =>
        (LoginCardType)LoginCardTransitionerIndex;

    public bool CanRestoreSavedSession =>
        settingsStore.Settings.Login.AutoLoginToLastAccount                                                  &&
        accountService.CurrentAccount is { QuickLoginEnabled: true, LoginSessionSecret.Length: > 0 } account &&
        !credentialService.HasUnavailableSecrets(account)                                                    &&
        credentialService.CurrentCredType != CredType.WindowsHello;

    #region 启动

    public void ApplyStartupDefaults()
    {
        var versionLevel = settingsStore.Settings.Patch.VersionUpgradeLevel;

        while (versionLevel < CURRENT_VERSION_LEVEL)
        {
            switch (versionLevel)
            {
                case 0:
                    ApplyInjectionDelayForInjectors();

                    break;

                case 1:
                    settingsStore.Update(settings => settings.UI.MainWindowPlacement = null);

                    break;

                default:
                    throw new ArgumentOutOfRangeException(nameof(versionLevel), versionLevel, "未知的配置版本等级");
            }

            versionLevel++;
        }

        settingsStore.Update(settings => settings.Patch.VersionUpgradeLevel = versionLevel);
    }

    public async Task RunStartupTasksAsync()
    {
        var lastAccountID = accountService.CurrentAccountID;

        var loginTask = Task.CompletedTask;

        loginPresenter.Invoke
        (() =>
            {
                LoginPage.IsFastLogin = settingsStore.Settings.Game.FastLogin;
                SwitchToCurrentAccount();

                var account = accountService.CurrentAccount;

                if (CanRestoreSavedSession                                                        &&
                    !string.IsNullOrWhiteSpace(lastAccountID)                                     &&
                    account is { QuickLoginEnabled: true, LoginSessionSecret.Length: > 0 }        &&
                    string.Equals(account.ID,         lastAccountID,    StringComparison.Ordinal) &&
                    string.Equals(LoginPage.Username, account.UserName, StringComparison.Ordinal) &&
                    CurrentGameLaunchContext   == null                                            &&
                    LoginCardTransitionerIndex == (int)LoginCardType.MainPage)
                {
                    loginTask = loginUseCase.StartLoginAsync
                    (
                        new LoginRequest
                        {
                            LoginType = account.IsWeGame ?
                                            LoginType.WeGame :
                                            LoginType.Slide,
                            Username          = account.UserName,
                            Password          = string.Empty,
                            QuickLoginEnabled = true,
                            ReadWeGameInfo    = false,
                            Action            = LoginAfterAction.Start,
                            IsAutomaticLogin  = true
                        }
                    );
                }
            }
        );

        await loginTask.ConfigureAwait(false);
        _ = News.RefreshHeadlinesAsync();

        var accountType = accountService.CurrentAccount?.AccountType ?? settingsStore.Settings.Login.SelectedLoginType.ToAccountType(XIVAccountType.Sdo);

        _ = diagnosticsService.LogTroubleshootingAsync(settingsStore.Settings.Game.GetGamePath(accountType));
    }

    public void ShowCredTypeRecoveryMessage()
    {
        var result = startupContext.CredTypeApplyResult;
        if (result is not { WasFallbackApplied: true } || string.IsNullOrWhiteSpace(result.UserMessage))
            return;

        _ = dialogService.ShowInfoAsync(result.UserMessage, "自动登录加密方式已恢复");
    }

    #endregion

    #region 界面控制

    public void SwitchCard
    (
        LoginCardType card,
        bool          shouldCancelLogin = true
    ) =>
        loginPresenter.Invoke
        (() =>
            {
                if (shouldCancelLogin)
                    CancelLogin();

                if (card == LoginCardType.InjectMode)
                {
                    var currentCard = CurrentLoginCard;
                    if (currentCard != LoginCardType.InjectMode && currentCard != LoginCardType.Logining)
                        injectModeSourceCard = currentCard;

                    InjectPage.ReturnButtonText = injectModeSourceCard == LoginCardType.Dashboard ?
                                                      "返回主页面" :
                                                      "返回账号登录";
                }

                LoginCardTransitionerIndex = (int)card;

                InjectPage.SetActive(LoginCardTransitionerIndex == (int)LoginCardType.InjectMode);
            }
        );

    public void CancelLogin() =>
        loginUseCase.CancelLogin();

    public void ActivateLauncher() =>
        ActivateRequested?.Invoke();

    public void HideLauncher() =>
        HideRequested?.Invoke();

    public void ShowSnackbar
    (
        string message
    ) =>
        SnackbarRequested?.Invoke(message);

    [RelayCommand]
    private void AccountSwitcherButton() =>
        SwitchCard(LoginCardType.AccountSwitcher);

    #endregion

    #region 账号操作

    private int accountFormSwitchDepth;

    public bool IsSwitchingAccountForm => accountFormSwitchDepth > 0;

    public void SwitchAccount
    (
        XIVAccount account,
        bool       saveAsCurrent
    )
    {
        accountFormSwitchDepth++;

        try
        {
            if (saveAsCurrent)
                accountService.CurrentAccount = account;

            var hasUnavailableSecrets = credentialService.HasUnavailableSecrets(account);

            LoginPage.IsFastLogin = account.QuickLoginEnabled;
            LoginPage.Password    = string.Empty;
            LoginPasswordDisplayRequested?.Invoke(string.Empty);

            switch (account.AccountType)
            {
                case XIVAccountType.Sdo:
                    var nextLoginType = !hasUnavailableSecrets && !string.IsNullOrWhiteSpace(account.SdoPassword) ?
                                            LoginType.Static :
                                            LoginType.Slide;

                    LoginPage.SelectLoginType(nextLoginType);
                    LoginPage.Username = account.UserName;

                    if (nextLoginType != LoginType.Static)
                        break;

                    LoginPasswordDisplayRequested?.Invoke(PRESUDO_PASSWORD);
                    LoginPage.Password = PRESUDO_PASSWORD;

                    break;

                case XIVAccountType.WeGame:
                    LoginPage.SelectLoginType(LoginType.WeGame);
                    LoginPage.Username = account.WeGameLoginAccount;

                    if (!hasUnavailableSecrets && !string.IsNullOrWhiteSpace(account.WeGameQuickLoginSecret))
                    {
                        LoginPasswordDisplayRequested?.Invoke(PRESUDO_PASSWORD);
                        LoginPage.Password = PRESUDO_PASSWORD;

                        break;
                    }

                    LoginPage.IsReadWegameInfo = false;

                    break;
            }
        }
        finally
        {
            accountFormSwitchDepth--;
        }
    }

    public void SwitchAccountFromSwitcher()
    {
        var selectedAccount = AccountSwitcher.SelectCurrentAccount();
        if (selectedAccount == null)
            return;

        SwitchAccount(selectedAccount, true);
        SwitchCard(LoginCardType.MainPage, false);
    }

    public void SwitchToCurrentAccount()
    {
        if (accountService.CurrentAccount is { } account)
            SwitchAccount(account, false);
    }

    public void ClearCurrentAccount()
    {
        accountService.ClearCurrentAccount();
        AccountSwitcher.RefreshEntries(null, false);
    }

    public void CopyAccountField
    (
        string text
    )
    {
        var copyThread = new Thread
        (() =>
            {
                var copied = ClipboardService.TrySetText(text);
                ShowSnackbar
                (
                    copied ?
                        $"已复制: {text}" :
                        "复制失败, 剪贴板被占用"
                );
            }
        )
        {
            IsBackground = true,
            Name         = "ClipboardCopy"
        };
        copyThread.Start();
    }

    private void OnAccountRemoved
    (
        string removedUserName
    ) =>
        loginPresenter.Invoke
        (() =>
            {
                if (string.Equals(LoginPage.Username, removedUserName, StringComparison.Ordinal))
                    LoginPage.Username = string.Empty;
            }
        );

    #endregion

    #region 仪表盘

    public void UpdateDashboard
    (
        LoginResult loginResult
    )
    {
        var oauth = loginResult.OAuthLogin;
        if (oauth == null)
            return;

        RefreshDashboardAccountInfo(ResolveDashboardAccount(), oauth.InputUserID);
        RefreshGameVersion();
    }

    private XIVAccount? ResolveDashboardAccount()
    {
        var context = CurrentGameLaunchContext;
        return context == null ?
                   null :
                   accountService.FindAccount(context.LoginResult.OAuthLogin?.InputUserID, context.AccountType);
    }

    private void RefreshDashboardAccountInfo
    (
        XIVAccount? account,
        string?     fallbackAccountName
    )
    {
        var accountName = string.IsNullOrWhiteSpace(account?.UserName) ?
                              fallbackAccountName ?? string.Empty :
                              account.UserName;
        var hasRemark = !string.IsNullOrWhiteSpace(account?.UserDefinedName);

        DashboardPage.AccountName = accountName;
        DashboardPage.AccountDisplayName = hasRemark ?
                                               account!.UserDefinedName :
                                               accountName;
        DashboardPage.HasAccountRemark = hasRemark;
        DashboardPage.ProfileImage = account != null ?
                                         AccountSwitcherEntry.GetProfileImage(account) :
                                         AccountSwitcherEntry.GetDefaultProfileImage();
    }

    private void HandleOpenAccountProfile()
    {
        var account = ResolveDashboardAccount();
        if (account == null)
            return;

        if (!dialogService.ShowProfilePictureInput(account, out var profileImagePath))
            return;

        if (string.IsNullOrWhiteSpace(profileImagePath))
            AccountSwitcherEntry.RemoveCustomProfileImage(account);
        else
            AccountSwitcherEntry.SaveCustomProfileImage(account, profileImagePath);

        accountService.Save();
        RefreshDashboardAccountInfo(account, account.UserName);
        AccountSwitcher.RefreshEntries(accountService.CurrentAccountID, false);
    }

    public void RefreshGameVersion()
    {
        var accountType = ResolveAccountType();
        var gamePath    = settingsStore.Settings.Game.GetGamePath(accountType);

        DashboardPage.GameVersion = gamePath != null ?
                                        Repository.Ffxiv.GetVer(gamePath) :
                                        string.Empty;
    }

    private void HandleStartGameFromDashboard
    (
        LoginAfterAction action
    )
    {
        if (IsLaunchingGame || CurrentGameLaunchContext is not { } launchContext)
            return;

        IsLaunchingGame = true;
        IsEnabled       = false;

        if (action == LoginAfterAction.Start && DashboardPage.IsGameUpdateAvailable)
        {
            _ = Task.Run
            (async () =>
                {
                    try
                    {
                        await gameLaunchUseCase.InstallGamePatchAsync(true).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        ShowUnexpectedException(ex, "Dashboard/UpdateGame");
                    }
                    finally
                    {
                        RestoreDashboardAfterStart(null);
                    }
                }
            );

            return;
        }

        _ = Task.Run
        (async () =>
            {
                try
                {
                    var shouldExit = await gameLaunchUseCase.LaunchGameWithRetryLoopAsync(launchContext, action).ConfigureAwait(false);

                    if (shouldExit && settingsStore.Settings.Game.ExitLauncherWhenGameExit)
                        Environment.Exit(0);
                }
                catch (Exception ex)
                {
                    ShowUnexpectedException(ex, "Dashboard/StartGame");
                }
                finally
                {
                    RestoreDashboardAfterStart(launchContext);
                }
            }
        );
    }

    private void HandleSwitchAccount()
    {
        CancelLogin();
        CurrentGameLaunchContext = null;
        SwitchCard(LoginCardType.MainPage);
        AccountSwitcher.RefreshEntries(accountService.CurrentAccountID, false);
        SwitchToCurrentAccount();
    }

    private void HandleOpenDeviceProfile()
    {
        var account = ResolveDashboardAccount();
        if (account == null)
            return;

        dialogService.ShowAccountDeviceProfileSettings(account);
        AccountSwitcher.RefreshEntries(accountService.CurrentAccountID, false);
    }

    private async Task HandleOpenAuthenticatedSiteAsync
    (
        string serviceURL,
        string appID
    )
    {
        var launchContext = CurrentGameLaunchContext;

        if (launchContext == null)
        {
            await dialogService.ShowErrorAsync("无法打开已登录的官方网站：当前登录上下文不存在", "打开官方网站失败").ConfigureAwait(true);
            return;
        }

        try
        {
            var loginURI = await loginSessionService.AcquireWebLoginURIAsync(launchContext, serviceURL, appID).ConfigureAwait(false);
            externalLaunchService.OpenURL(loginURI.AbsoluteUri);
        }
        catch (LoginSessionExpiredException ex)
        {
            HandleExpiredSession(launchContext, ex.Message);
        }
        catch (Exception ex)
        {
            await dialogService.ShowErrorAsync($"无法打开已登录的官方网站：{ex.Message}", "打开官方网站失败").ConfigureAwait(true);
        }
    }

    private void FakeStartGame()
    {
        if (CurrentGameLaunchContext != null)
            return;

        var fakeContext = new GameLaunchContext
        (
            new LoginResult
            {
                OAuthLogin = new OAuthLoginResult
                {
                    MaxExpansion  = 5,
                    Playable      = true,
                    Region        = 0,
                    SessionID     = "0",
                    TermsAccepted = true,
                    SndaID        = "114514"
                },
                State    = LoginState.Ok,
                UniqueID = "0"
            },
            XIVAccountType.Sdo
        );

        _ = Task.Run(() => gameLaunchUseCase.StartGameAsync(fakeContext, false, false, false));
    }

    private void RestoreDashboardAfterStart(GameLaunchContext? launchedContext) =>
        loginPresenter.Invoke
        (() =>
            {
                IsLaunchingGame = false;
                IsEnabled       = true;
                ActivateLauncher();

                if (launchedContext == null)
                {
                    if (CurrentGameLaunchContext != null)
                        SwitchCard(LoginCardType.Dashboard, false);

                    return;
                }

                if (!ReferenceEquals(CurrentGameLaunchContext, launchedContext))
                    return;

                if (launchedContext.IsSessionExpired)
                {
                    ReturnToLoginAfterSessionExpired("登录会话已过期，请重新登录");
                    return;
                }

                RefreshDashboardAccountInfo(ResolveDashboardAccount(), launchedContext.LoginResult.OAuthLogin?.InputUserID);
                SwitchCard(LoginCardType.Dashboard, false);
            }
        );

    private void HandleExpiredSession
    (
        GameLaunchContext expiredContext,
        string            message
    ) =>
        loginPresenter.Invoke
        (() =>
            {
                if (!ReferenceEquals(CurrentGameLaunchContext, expiredContext))
                    return;

                ReturnToLoginAfterSessionExpired(message);
            }
        );

    private void ReturnToLoginAfterSessionExpired
    (
        string message
    )
    {
        CurrentGameLaunchContext = null;
        SwitchCard(LoginCardType.MainPage);
        AccountSwitcher.RefreshEntries(accountService.CurrentAccountID, false);
        SwitchToCurrentAccount();
        ShowSnackbar(message);
    }

    private void ShowUnexpectedException
    (
        Exception exception,
        string    context
    ) =>
        _ = dialogService.ShowExceptionAsync(exception, context);

    private void OnGameUpdateAvailabilityChanged
    (
        bool needsUpdate
    ) =>
        loginPresenter.Invoke(() => DashboardPage.IsGameUpdateAvailable = needsUpdate);

    #endregion

    #region 呈现器回调

    public void OpenNews
    (
        News item
    )
    {
        if (!string.IsNullOrEmpty(item.URL))
            externalLaunchService.OpenURL(item.URL);
    }

    public void OpenNewsCenter() =>
        externalLaunchService.OpenURL(Links.SDO_NEWS_CENTER_URL);

    public void OpenBanner
    (
        int index
    )
    {
        var url = News.GetBannerURL(index);

        if (string.IsNullOrEmpty(url))
            return;

        externalLaunchService.OpenURL(url);
    }

    public ILoginWorkflowUI CreateLoginWorkflowInteraction() =>
        WorkflowInteractionFactory?.Invoke() ?? throw new InvalidOperationException("登录工作流交互尚未绑定主窗口");

    public Task<bool> ConfirmGameClientFileTaskAsync
    (
        GameClientFileTaskKind kind
    )
    {
        string message;
        string title;

        switch (kind)
        {
            case GameClientFileTaskKind.Repair:
                message = "即将扫描游戏文件完整性，并下载安装存在异常的文件、归档多余的文件，是否要开始？";
                title   = "修复游戏文件";

                break;

            case GameClientFileTaskKind.IntegrityCheck:
                message = "即将检查游戏文件完整性，是否要开始？";
                title   = "检查游戏完整性";

                break;

            case GameClientFileTaskKind.FreshInstall:
                message = "未检测到游戏安装，即将下载安装完整游戏，是否要开始？";
                title   = "安装游戏文件";

                break;

            default:
                return Task.FromResult(true);
        }

        return dialogService.ConfirmAsync(message, title, "开始");
    }

    public Task ShowLoginMessageAsync
    (
        LoginPresentationRequest request,
        LoginMessageKind         kind,
        LoginFailureSeverity     severity
    )
    {
        var tone = kind switch
        {
            LoginMessageKind.Warning  => DialogTone.Warning,
            LoginMessageKind.Error    => DialogTone.Error,
            LoginMessageKind.Question => DialogTone.Question,
            _                         => DialogTone.Info
        };
        var tools = severity == LoginFailureSeverity.Unexpected ?
                        DialogToolActions.DiagnosticDefault :
                        DialogToolActions.None;

        var title = string.IsNullOrWhiteSpace(request.Title) ?
                        AppBranding.LAUNCHER_TITLE :
                        request.Title;

        return tone switch
        {
            DialogTone.Warning => dialogService.ShowWarningAsync(request.Message, title, toolActions: tools),
            DialogTone.Error   => dialogService.ShowErrorAsync(request.Message, title, toolActions: tools),
            _                  => dialogService.ShowInfoAsync(request.Message, title, toolActions: tools)
        };
    }

    public Task<bool> ConfirmLoginAsync
    (
        LoginPresentationRequest request
    ) =>
        dialogService.ConfirmAsync
        (
            request.Message,
            string.IsNullOrWhiteSpace(request.Title) ?
                AppBranding.LAUNCHER_TITLE :
                request.Title,
            "是",
            "否"
        );

    #endregion

    #region 事件

    public void OnWindowClosed
    (
        object? sender,
        object  args
    )
    {
        DalamudStatus.Detach();
        GameUpdateMonitor.Stop();
        InjectPage.StopRefreshing(true);
        CancelLogin();
        WpfApplication.Current.Shutdown();
    }

    public void OnWindowClosing
    (
        object?         sender,
        CancelEventArgs args
    )
    {
        if (!IsLoggingIn)
            return;

        args.Cancel = true;
    }

    #endregion

    #region Bindings

    public bool IsLoggingIn
    {
        get;
        set
        {
            if (!SetProperty(ref field, value))
                return;

            RefreshCommandStates();
        }
    }

    public bool IsLaunchingGame
    {
        get;
        private set
        {
            if (!SetProperty(ref field, value))
                return;

            RefreshCommandStates();
        }
    }

    private void RefreshCommandStates()
    {
        LoginPage.RefreshCommandStates();
        InjectPage.RefreshCommandStates();
        DashboardPage.RefreshCommandStates();
    }

    [ObservableProperty]
    public partial bool IsEnabled { get; set; }

    [ObservableProperty]
    public partial int LoginCardTransitionerIndex { get; set; } = 1;

    [ObservableProperty]
    public partial bool IsLoadingDialogOpen { get; set; }

    [ObservableProperty]
    public partial string LoadingDialogMessage { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAppearanceSystem), nameof(IsAppearanceLight), nameof(IsAppearanceDark))]
    public partial AppearanceMode SelectedAppearanceMode { get; set; } = AppearanceMode.Dark;

    partial void OnSelectedAppearanceModeChanged
    (
        AppearanceMode value
    )
    {
        if (isInitializingTheme)
            return;

        hasPendingCustomAccentSave = false;
        ApplyAndSaveTheme(value, SelectedThemeAccent, GetEffectiveCustomAccentColorForApply());
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAccentOrange), nameof(IsAccentBlue), nameof(IsAccentPurple), nameof(IsAccentCustom))]
    public partial ThemeAccent SelectedThemeAccent { get; set; } = ThemeAccent.Orange;

    partial void OnSelectedThemeAccentChanged
    (
        ThemeAccent value
    )
    {
        if (isInitializingTheme)
            return;

        hasPendingCustomAccentSave = false;
        ApplyAndSaveTheme(SelectedAppearanceMode, value, GetEffectiveCustomAccentColorForApply());
    }

    [ObservableProperty]
    public partial Color CustomAccentColorValue { get; set; } = Color.FromRgb(0x26, 0xA6, 0x9A);

    partial void OnCustomAccentColorValueChanged
    (
        Color value
    )
    {
        if (isInitializingTheme || isSyncingCustomAccent)
            return;

        var hex = ThemeManager.FormatColorCode(value);

        isSyncingCustomAccent = true;
        try
        {
            CustomAccentHexText = hex;
        }
        finally
        {
            isSyncingCustomAccent = false;
        }

        if (SelectedThemeAccent != ThemeAccent.Custom)
        {
            isInitializingTheme = true;
            try
            {
                SelectedThemeAccent = ThemeAccent.Custom;
            }
            finally
            {
                isInitializingTheme = false;
            }
        }

        ThemeManager.Apply(SelectedAppearanceMode, ThemeAccent.Custom, hex);
        hasPendingCustomAccentSave = true;
    }

    [ObservableProperty]
    public partial string CustomAccentHexText { get; set; } = "#26A69A";

    partial void OnCustomAccentHexTextChanged
    (
        string value
    )
    {
        if (isInitializingTheme || isSyncingCustomAccent)
            return;

        if (!UISettings.TryNormalizeColorCode(value, out var normalized, allowShort: false) ||
            !ThemeManager.TryParseColor(normalized, out var parsed))
            return;

        isSyncingCustomAccent = true;
        try
        {
            CustomAccentColorValue = parsed;
        }
        finally
        {
            isSyncingCustomAccent = false;
        }

        if (SelectedThemeAccent != ThemeAccent.Custom)
        {
            isInitializingTheme = true;
            try
            {
                SelectedThemeAccent = ThemeAccent.Custom;
            }
            finally
            {
                isInitializingTheme = false;
            }
        }

        ThemeManager.Apply(SelectedAppearanceMode, ThemeAccent.Custom, normalized);
        hasPendingCustomAccentSave = true;
    }

    public bool IsAppearanceSystem
    {
        get => SelectedAppearanceMode == AppearanceMode.System;
        set
        {
            if (value)
                SelectedAppearanceMode = AppearanceMode.System;
        }
    }

    public bool IsAppearanceLight
    {
        get => SelectedAppearanceMode == AppearanceMode.Light;
        set
        {
            if (value)
                SelectedAppearanceMode = AppearanceMode.Light;
        }
    }

    public bool IsAppearanceDark
    {
        get => SelectedAppearanceMode == AppearanceMode.Dark;
        set
        {
            if (value)
                SelectedAppearanceMode = AppearanceMode.Dark;
        }
    }

    public bool IsAccentOrange
    {
        get => SelectedThemeAccent == ThemeAccent.Orange;
        set
        {
            if (value)
                SelectedThemeAccent = ThemeAccent.Orange;
        }
    }

    public bool IsAccentBlue
    {
        get => SelectedThemeAccent == ThemeAccent.Blue;
        set
        {
            if (value)
                SelectedThemeAccent = ThemeAccent.Blue;
        }
    }

    public bool IsAccentPurple
    {
        get => SelectedThemeAccent == ThemeAccent.Purple;
        set
        {
            if (value)
                SelectedThemeAccent = ThemeAccent.Purple;
        }
    }

    public bool IsAccentCustom
    {
        get => SelectedThemeAccent == ThemeAccent.Custom;
        set
        {
            if (value)
                SelectCustomAccent();
        }
    }

    public void CommitCustomAccentHexInput()
    {
        if (UISettings.TryNormalizeColorCode(CustomAccentHexText, out var normalized) &&
            ThemeManager.TryParseColor(normalized, out var parsed))
        {
            var needsCommit = hasPendingCustomAccentSave ||
                              SelectedThemeAccent != ThemeAccent.Custom ||
                              !string.Equals(settingsStore.Settings.UI.CustomAccentColor, normalized, StringComparison.Ordinal);

            isSyncingCustomAccent = true;
            try
            {
                CustomAccentColorValue = parsed;
                CustomAccentHexText    = normalized;
            }
            finally
            {
                isSyncingCustomAccent = false;
            }

            if (SelectedThemeAccent != ThemeAccent.Custom)
            {
                isInitializingTheme = true;
                try
                {
                    SelectedThemeAccent = ThemeAccent.Custom;
                }
                finally
                {
                    isInitializingTheme = false;
                }
            }

            if (needsCommit)
            {
                hasPendingCustomAccentSave = false;
                ApplyAndSaveTheme(SelectedAppearanceMode, ThemeAccent.Custom, normalized);
            }

            return;
        }

        isSyncingCustomAccent = true;
        try
        {
            CustomAccentHexText = ThemeManager.FormatColorCode(CustomAccentColorValue);
        }
        finally
        {
            isSyncingCustomAccent = false;
        }
    }

    public void CommitPendingCustomAccent()
    {
        if (!hasPendingCustomAccentSave)
            return;

        hasPendingCustomAccentSave = false;
        ApplyAndSaveTheme(SelectedAppearanceMode, SelectedThemeAccent, ThemeManager.FormatColorCode(CustomAccentColorValue));
    }

    #endregion

    #region 私有辅助

    private void ShowLoadingDialog
    (
        string message
    )
    {
        IsLoadingDialogOpen  = true;
        LoadingDialogMessage = message;
    }

    private void HideLoadingDialog() =>
        IsLoadingDialogOpen = false;

    private void InitializeThemeSelection()
    {
        var ui = settingsStore.Settings.UI;

        isInitializingTheme   = true;
        isSyncingCustomAccent = true;
        try
        {
            SelectedAppearanceMode = ui.AppearanceMode;
            SelectedThemeAccent    = ui.Accent;

            if (ThemeManager.TryParseColor(ui.CustomAccentColor, out var savedCustom))
            {
                CustomAccentColorValue = savedCustom;
                CustomAccentHexText    = ThemeManager.FormatColorCode(savedCustom);
            }
            else
            {
                CustomAccentColorValue = Color.FromRgb(0x26, 0xA6, 0x9A);
                CustomAccentHexText    = "#26A69A";
            }

            hasPendingCustomAccentSave = false;
        }
        finally
        {
            isSyncingCustomAccent = false;
            isInitializingTheme   = false;
        }
    }

    private void SelectCustomAccent()
    {
        if (string.IsNullOrWhiteSpace(settingsStore.Settings.UI.CustomAccentColor))
        {
            var initialColor = ThemeManager.CurrentAccentColor;
            isSyncingCustomAccent = true;
            try
            {
                CustomAccentColorValue = initialColor;
                CustomAccentHexText    = ThemeManager.FormatColorCode(initialColor);
            }
            finally
            {
                isSyncingCustomAccent = false;
            }
        }

        SelectedThemeAccent = ThemeAccent.Custom;
    }

    private string? GetEffectiveCustomAccentColorForApply() =>
        SelectedThemeAccent == ThemeAccent.Custom ?
            ThemeManager.FormatColorCode(CustomAccentColorValue) :
            settingsStore.Settings.UI.CustomAccentColor;

    private void ApplyAndSaveTheme
    (
        AppearanceMode mode,
        ThemeAccent    accent,
        string?        customAccentColor
    )
    {
        ThemeManager.Apply(mode, accent, customAccentColor);

        try
        {
            settingsStore.Update
            (settings =>
                {
                    settings.UI.AppearanceMode = mode;
                    settings.UI.Accent         = accent;

                    if (accent == ThemeAccent.Custom &&
                        UISettings.TryNormalizeColorCode(customAccentColor, out var normalized))
                        settings.UI.CustomAccentColor = normalized;
                }
            );
        }
        catch (Exception ex)
        {
            Log.Error(ex, "保存外观配置失败");

            var saved = settingsStore.Settings.UI;
            InitializeThemeSelection();
            ThemeManager.Apply(saved.AppearanceMode, saved.Accent, saved.CustomAccentColor);
        }
    }

    private XIVAccountType ResolveAccountType() =>
        CurrentGameLaunchContext?.AccountType ?? accountService.CurrentAccount?.AccountType ?? LoginPage.LoginTypeOption.LoginType.ToAccountType(XIVAccountType.Sdo);

    private void ApplyInjectionDelayForInjectors()
    {
        try
        {
            var hasInjector = Process.GetProcesses().Any
            (process =>
                 process.ProcessName.Contains
                     ("rtss", StringComparison.OrdinalIgnoreCase) ||
                 process.ProcessName.Contains("skifsvc64", StringComparison.OrdinalIgnoreCase)
            );

            if (!hasInjector)
                return;

            settingsStore.Update(settings => settings.Dalamud.InjectionDelayMS = 4000);
            Log.Information("RTSS/SpecialK detected, setting delay");
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not check for RTSS/SpecialK");
        }
    }

    #endregion
}
