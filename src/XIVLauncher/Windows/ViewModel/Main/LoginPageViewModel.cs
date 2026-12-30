using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Serilog;
using XIVLauncher.Accounts;
using XIVLauncher.Application.GameClientFiles;
using XIVLauncher.Game;
using XIVLauncher.Login.Models;
using XIVLauncher.Settings;

namespace XIVLauncher.Windows.ViewModel.Main;

public sealed partial class LoginPageViewModel : ObservableObject
{
    private readonly ISettingsStore  settingsStore;
    private readonly IAccountService accountService;

    private readonly Func<bool>                                   isBusyFunc;
    private readonly Action<LoginPageViewModel, LoginAfterAction> requestLoginAction;
    private readonly Func<GameClientFileTaskKind, Task>           requestGameClientFileTaskAction;
    private readonly Action                                       requestCancelLoginAction;
    private readonly Action<LoginPageViewModel>                   requestRefreshQrCodeAction;
    private readonly Action                                       requestShowInjectPageAction;
    private readonly Action                                       requestBackToMainPageAction;
    private readonly Action                                       requestFakeStartAction;

    public LoginPageViewModel
    (
        ISettingsStore                               settingsStore,
        IAccountService                              accountService,
        Func<bool>                                   isBusyFunc,
        Action<LoginPageViewModel, LoginAfterAction> requestLoginAction,
        Func<GameClientFileTaskKind, Task>           requestGameClientFileTaskAction,
        Action                                       requestCancelLoginAction,
        Action<LoginPageViewModel>                   requestRefreshQrCodeAction,
        Action                                       requestShowInjectPageAction,
        Action                                       requestBackToMainPageAction,
        Action                                       requestFakeStartAction
    )
    {
        this.settingsStore                   = settingsStore;
        this.accountService                  = accountService;
        this.isBusyFunc                      = isBusyFunc;
        this.requestLoginAction              = requestLoginAction;
        this.requestGameClientFileTaskAction = requestGameClientFileTaskAction;
        this.requestCancelLoginAction        = requestCancelLoginAction;
        this.requestRefreshQrCodeAction      = requestRefreshQrCodeAction;
        this.requestShowInjectPageAction     = requestShowInjectPageAction;
        this.requestBackToMainPageAction     = requestBackToMainPageAction;
        this.requestFakeStartAction          = requestFakeStartAction;

        LoginTypeOptions = [.. LoginTypeOption.Get()];

        loginTypeOption = LoginTypeOptions.FirstOrDefault(x => x.LoginType == settingsStore.Settings.Login.SelectedLoginType) ??
                          LoginTypeOptions.First(x => x.LoginType          == LoginType.Slide);

        ApplyLoginType(loginTypeOption.LoginType);
    }

    public LoginTypeOption[] LoginTypeOptions { get; }

    [ObservableProperty]
    public partial bool IsFastLogin { get; set; }

    [ObservableProperty]
    public partial bool IsFastLoginEnabled { get; private set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTemporaryAreaSelectionVisible))]
    public partial bool IsTemporaryAccount { get; set; }

    partial void OnIsTemporaryAccountChanged(bool value)
    {
        if (isApplyingLoginType)
            return;

        if (value)
        {
            fastLoginBeforeTemporaryAccount = IsFastLogin;
            IsFastLogin                     = false;
            IsFastLoginEnabled              = false;
            FastLoginToolTip                = TEMPORARY_ACCOUNT_FAST_LOGIN_TOOLTIP;
            UsernameHint                    = "临时账号";
            UsernameToolTip                 = "输入临时账号";
            PasswordHint                    = "临时密码";
            SelectedTemporaryArea           = null;

            _ = EnsureTemporaryAreasLoadedAsync();
        }
        else
        {
            IsFastLogin           = fastLoginBeforeTemporaryAccount;
            IsFastLoginEnabled    = true;
            FastLoginToolTip      = DEFAULT_FAST_LOGIN_TOOLTIP;
            UsernameHint          = "盛趣账号";
            UsernameToolTip       = "输入盛趣账号";
            PasswordHint          = "密码";
            SelectedTemporaryArea = null;
        }

        RefreshAccountStatus();
        RefreshStartLoginState();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTemporaryAreaSelectionVisible))]
    public partial bool IsTemporaryAccountVisible { get; private set; }

    public bool IsTemporaryAreaSelectionVisible => IsTemporaryAccountVisible && IsTemporaryAccount;

    [ObservableProperty]
    public partial GameServerEndpoint[] TemporaryAreas { get; private set; } = [];

    [ObservableProperty]
    public partial GameServerEndpoint? SelectedTemporaryArea { get; set; }

    partial void OnSelectedTemporaryAreaChanged(GameServerEndpoint? value)
    {
        if (!isApplyingLoginType)
            RefreshStartLoginState();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTemporaryAreaSelectionEnabled))]
    [NotifyPropertyChangedFor(nameof(TemporaryAreaHint))]
    [NotifyCanExecuteChangedFor(nameof(RetryLoadTemporaryAreasCommand))]
    public partial bool IsLoadingTemporaryAreas { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTemporaryAreaComboBoxVisible))]
    [NotifyPropertyChangedFor(nameof(IsTemporaryAreaSelectionEnabled))]
    public partial bool HasTemporaryAreasLoadFailed { get; private set; }

    public bool IsTemporaryAreaComboBoxVisible => !HasTemporaryAreasLoadFailed;

    public bool IsTemporaryAreaSelectionEnabled => !IsLoadingTemporaryAreas && !HasTemporaryAreasLoadFailed;

    public string TemporaryAreaHint => IsLoadingTemporaryAreas ?
                                           "正在获取大区列表…" :
                                           "原大区";

    [ObservableProperty]
    public partial string FastLoginToolTip { get; private set; } = DEFAULT_FAST_LOGIN_TOOLTIP;

    [ObservableProperty]
    public partial bool IsReadWegameInfo { get; set; }

    partial void OnIsReadWegameInfoChanged(bool value)
    {
        if (isApplyingLoginType)
            return;

        RefreshStartLoginState();
    }

    [ObservableProperty]
    public partial string Username { get; set; } = string.Empty;

    partial void OnUsernameChanged(string value)
    {
        RefreshAccountStatus();

        if (!isApplyingLoginType)
            RefreshStartLoginState();
    }

    [ObservableProperty]
    public partial string Password { get; set; } = string.Empty;

    partial void OnPasswordChanged(string value)
    {
        if (!isApplyingLoginType)
            RefreshStartLoginState();
    }

    public LoginTypeOption LoginTypeOption
    {
        get => loginTypeOption;
        set
        {
            var previousGroup = loginTypeOption.Group;

            if (!SetProperty(ref loginTypeOption, value))
                return;

            settingsStore.Update(settings => settings.Login.SelectedLoginType = value.LoginType);
            if (previousGroup != value.Group)
                Username = string.Empty;
            Password = string.Empty;
            ApplyLoginType(value.LoginType);
        }
    }

    [ObservableProperty]
    public partial string LoginMessage { get; set; } = string.Empty;

    [ObservableProperty]
    public partial BitmapImage? QRCodeBitmapImage { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RefreshQrCodeCommand))]
    public partial bool IsQrCodeExpired { get; set; }

    public bool CanStartLogin => !isBusyFunc() && IsLoginInputComplete;

    [ObservableProperty]
    public partial bool IsUsernameVisible { get; private set; } = true;

    [ObservableProperty]
    public partial bool IsPasswordVisible { get; private set; }

    [ObservableProperty]
    public partial bool IsFastLoginVisible { get; private set; } = true;

    [ObservableProperty]
    public partial bool IsReadWegameInfoVisible { get; private set; }

    [ObservableProperty]
    public partial string FastLoginText { get; private set; } = "记住账号";

    [ObservableProperty]
    public partial bool IsNewAccountBadgeVisible { get; private set; }

    [ObservableProperty]
    public partial string UsernameHint { get; private set; } = "盛趣账号";

    [ObservableProperty]
    public partial string UsernameToolTip { get; private set; } = "输入盛趣账号";

    [ObservableProperty]
    public partial string PasswordHint { get; private set; } = "密码";

    [ObservableProperty]
    public partial string ReadWeGameInfoText { get; private set; } = "重新获取账号信息";

    [ObservableProperty]
    public partial string ReadWeGameInfoToolTip { get; private set; } = "勾选后启动 WeGame 并读取当前启动账号的 SndaID 和 SID";

    public void SelectLoginType
    (
        LoginType loginType
    )
    {
        var option = LoginTypeOptions.FirstOrDefault(x => x.LoginType == loginType);

        if (option != null)
            LoginTypeOption = option;
    }

    public void RefreshCommandStates()
    {
        StartLoginCommand.NotifyCanExecuteChanged();
        LoginRepairCommand.NotifyCanExecuteChanged();
        RunIntegrityCheckCommand.NotifyCanExecuteChanged();
        LoginCancelCommand.NotifyCanExecuteChanged();
        RefreshQrCodeCommand.NotifyCanExecuteChanged();
        InjectModeSwitchCommand.NotifyCanExecuteChanged();
        BackToMainPageCommand.NotifyCanExecuteChanged();
        FakeStartCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanStartLogin));
    }

    private LoginTypeOption loginTypeOption = null!;

    private bool isApplyingLoginType;
    private bool fastLoginBeforeTemporaryAccount;
    private int  temporaryAreaLoadVersion;

    private bool IsLoginInputComplete => loginTypeOption.LoginType switch
    {
        LoginType.QRCode => true,
        LoginType.WeGame => !string.IsNullOrWhiteSpace(Username) || !string.IsNullOrWhiteSpace(Password) || IsReadWegameInfo || IsFastLogin,
        LoginType.Static when IsTemporaryAccount => !string.IsNullOrWhiteSpace(Username) &&
                                                    !string.IsNullOrWhiteSpace(Password) &&
                                                    !IsLoadingTemporaryAreas             &&
                                                    SelectedTemporaryArea != null,
        _ => !string.IsNullOrWhiteSpace(Username) && (!IsPasswordVisible || !string.IsNullOrWhiteSpace(Password))
    };

    [RelayCommand(CanExecute = nameof(CanStartLoginExecute))]
    private void StartLogin() =>
        requestLoginAction(this, LoginAfterAction.Start);

    private bool CanStartLoginExecute() => CanStartLogin;

    [RelayCommand(CanExecute = nameof(CanExecuteWhenNotBusy))]
    private Task LoginRepair() =>
        requestGameClientFileTaskAction(GameClientFileTaskKind.Repair);

    [RelayCommand(CanExecute = nameof(CanExecuteWhenNotBusy))]
    private Task RunIntegrityCheck() =>
        requestGameClientFileTaskAction(GameClientFileTaskKind.IntegrityCheck);

    [RelayCommand]
    private void LoginCancel() =>
        requestCancelLoginAction();

    [RelayCommand(CanExecute = nameof(CanRefreshQrCode))]
    private void RefreshQrCode() =>
        requestRefreshQrCodeAction(this);

    private bool CanRefreshQrCode() =>
        !isBusyFunc() && IsQrCodeExpired;

    [RelayCommand(CanExecute = nameof(CanExecuteWhenNotBusy))]
    private void InjectModeSwitch() =>
        requestShowInjectPageAction();

    [RelayCommand]
    private void BackToMainPage() =>
        requestBackToMainPageAction();

    [RelayCommand(CanExecute = nameof(CanRetryLoadTemporaryAreas))]
    private Task RetryLoadTemporaryAreas() =>
        EnsureTemporaryAreasLoadedAsync(true);

    private bool CanRetryLoadTemporaryAreas() =>
        !IsLoadingTemporaryAreas;

    [RelayCommand(CanExecute = nameof(CanExecuteWhenNotBusy))]
    private void FakeStart() =>
        requestFakeStartAction();

    private bool CanExecuteWhenNotBusy() =>
        !isBusyFunc();

    private void ApplyLoginType
    (
        LoginType loginType
    )
    {
        isApplyingLoginType = true;

        try
        {
            IsUsernameVisible         = true;
            IsPasswordVisible         = false;
            IsFastLoginVisible        = true;
            IsTemporaryAccountVisible = false;
            IsTemporaryAccount        = false;
            SelectedTemporaryArea     = null;
            IsReadWegameInfoVisible   = false;
            FastLoginText             = "记住账号";
            FastLoginToolTip          = DEFAULT_FAST_LOGIN_TOOLTIP;
            UsernameHint              = "盛趣账号";
            UsernameToolTip           = "输入盛趣账号";
            PasswordHint              = "密码";
            ReadWeGameInfoText        = "重新获取账号信息";
            ReadWeGameInfoToolTip     = "勾选后将启动 WeGame 并读取当前启动账号信息";

            switch (loginType)
            {
                case LoginType.Slide:
                    IsFastLoginEnabled = true;
                    break;

                case LoginType.QRCode:
                    IsUsernameVisible  = false;
                    IsFastLoginEnabled = true;
                    break;

                case LoginType.Static:
                    IsPasswordVisible         = true;
                    IsFastLoginEnabled        = true;
                    IsTemporaryAccountVisible = true;
                    FastLoginText             = "记住账号";
                    break;

                case LoginType.WeGame:
                    IsPasswordVisible       = true;
                    IsFastLoginEnabled      = false;
                    IsFastLogin             = true;
                    IsReadWegameInfoVisible = true;
                    FastLoginText           = "记住账号";
                    ReadWeGameInfoText      = "强制重新抓包";
                    IsReadWegameInfo        = false;
                    UsernameHint            = "WeGame 账号（可选）";
                    UsernameToolTip         = "优先使用已保存账号或自动抓取得到的 WeGame 登录账号";
                    PasswordHint            = "登录令牌（可选）";
                    ReadWeGameInfoToolTip   = "勾选后跳过已保存令牌, 直接重新抓取";
                    break;
            }
        }
        finally
        {
            isApplyingLoginType = false;
        }

        RefreshAccountStatus();
        RefreshStartLoginState();
    }

    private async Task EnsureTemporaryAreasLoadedAsync
    (
        bool forceReload = false
    )
    {
        if (!forceReload && TemporaryAreas.Length > 0)
        {
            HasTemporaryAreasLoadFailed = false;
            return;
        }

        var loadVersion = Interlocked.Increment(ref temporaryAreaLoadVersion);
        IsLoadingTemporaryAreas     = true;
        HasTemporaryAreasLoadFailed = false;
        RefreshStartLoginState();

        try
        {
            var areas = await GameServerEndpoint.ResolveAllAsync();

            if (loadVersion != temporaryAreaLoadVersion)
                return;

            TemporaryAreas              = areas;
            HasTemporaryAreasLoadFailed = false;
        }
        catch (Exception ex)
        {
            if (loadVersion != temporaryAreaLoadVersion)
                return;

            Log.Warning(ex, "[LoginPage] 获取临时账号大区列表失败");
            TemporaryAreas              = [];
            SelectedTemporaryArea       = null;
            HasTemporaryAreasLoadFailed = true;
        }
        finally
        {
            if (loadVersion == temporaryAreaLoadVersion)
            {
                IsLoadingTemporaryAreas = false;
                RefreshStartLoginState();
            }
        }
    }

    private void RefreshAccountStatus()
    {
        if (IsTemporaryAccount)
        {
            IsNewAccountBadgeVisible = false;
            return;
        }

        var loginType = loginTypeOption.LoginType;
        var accountType = loginType == LoginType.WeGame ?
                              XIVAccountType.WeGame :
                              XIVAccountType.Sdo;

        var exists = !string.IsNullOrWhiteSpace(Username) && accountService.FindAccount(Username, accountType) != null;

        IsNewAccountBadgeVisible = IsUsernameVisible && !exists && !string.IsNullOrWhiteSpace(Username);
    }

    private void RefreshStartLoginState()
    {
        OnPropertyChanged(nameof(CanStartLogin));
        StartLoginCommand.NotifyCanExecuteChanged();
    }

    #region 常量

    private const string DEFAULT_FAST_LOGIN_TOOLTIP           = "勾选后，登录成功会保存账号信息，下次可免密快速登录。";
    private const string TEMPORARY_ACCOUNT_FAST_LOGIN_TOOLTIP = "临时账号不保存登录信息。";

    #endregion
}
