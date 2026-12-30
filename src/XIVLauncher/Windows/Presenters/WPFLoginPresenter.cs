using XIVLauncher.Application.GameClientFiles;
using XIVLauncher.Application.Login;
using XIVLauncher.Login.Client;
using XIVLauncher.Login.Models;
using XIVLauncher.Login.Workflow;
using XIVLauncher.Windows.Services;
using XIVLauncher.Windows.ViewModel.Main;
using XIVLauncher.Windows.ViewModel.Main.Models;

namespace XIVLauncher.Windows.Presenters;

internal sealed class WPFLoginPresenter
(
    IUIDispatcher dispatcher
) : ILoginPresenter
{
    public MainWindowViewModel? Host { get; set; }

    public bool IsLoggingIn
    {
        get => RequireHost().IsLoggingIn;
        set => dispatcher.Invoke(() => RequireHost().IsLoggingIn = value);
    }

    public bool IsEnabled
    {
        get => RequireHost().IsEnabled;
        set => dispatcher.Invoke(() => RequireHost().IsEnabled = value);
    }

    public LoginFlowCard CurrentCard =>
        ToFlowCard(RequireHost().CurrentLoginCard);

    public LoginType SelectedLoginType =>
        RequireHost().LoginPage.LoginTypeOption.LoginType;

    public string Username =>
        RequireHost().LoginPage.Username;

    public string Password =>
        RequireHost().LoginPage.Password;

    public bool IsFastLogin =>
        RequireHost().LoginPage.IsFastLogin;

    public bool IsTemporaryAccount =>
        RequireHost().LoginPage.IsTemporaryAccount;

    public string? SelectedTemporaryAreaID =>
        RequireHost().LoginPage.SelectedTemporaryArea?.AreaID;

    public string? SelectedTemporaryAreaName =>
        RequireHost().LoginPage.SelectedTemporaryArea?.AreaName;

    public bool IsReadWeGameInfo =>
        RequireHost().LoginPage.IsReadWegameInfo;

    public GameLaunchContext? CurrentGameLaunchContext
    {
        get => RequireHost().CurrentGameLaunchContext;
        set => dispatcher.Invoke(() => RequireHost().CurrentGameLaunchContext = value);
    }

    public void Invoke
    (
        Action action
    ) =>
        dispatcher.Invoke(action);

    public void SwitchCard
    (
        LoginFlowCard card
    ) =>
        dispatcher.Invoke(() => RequireHost().SwitchCard(ToCardType(card), false));

    public void SetQrCodeExpired() =>
        dispatcher.Invoke(() => RequireHost().LoginPage.IsQrCodeExpired = true);

    public void ResetQrCodeExpired() =>
        dispatcher.Invoke(() => RequireHost().LoginPage.IsQrCodeExpired = false);

    public void ShowSnackbar
    (
        string message
    ) =>
        dispatcher.Invoke(() => RequireHost().ShowSnackbar(message));

    public void Activate() =>
        dispatcher.Invoke(() => RequireHost().ActivateLauncher());

    public void ClearLoginMessage() =>
        dispatcher.Invoke(() => RequireHost().LoginPage.LoginMessage = string.Empty);

    public void SetLoginMessage
    (
        string message
    ) =>
        dispatcher.Invoke(() => RequireHost().LoginPage.LoginMessage = message);

    public void UpdateDashboard
    (
        LoginResult loginResult
    ) =>
        dispatcher.Invoke(() => RequireHost().UpdateDashboard(loginResult));

    public void RefreshGameVersion() =>
        dispatcher.Invoke(() => RequireHost().RefreshGameVersion());

    public void RefreshAccountSwitcher
    (
        string currentAccountID
    ) =>
        dispatcher.Invoke(() => RequireHost().AccountSwitcher.RefreshEntries(currentAccountID, false));

    public void OnLoginFlowCompleted() =>
        dispatcher.Invoke(() => RequireHost().News.RefreshNow());

    public ILoginWorkflowUI CreateWorkflowInteraction() =>
        RequireHost().CreateLoginWorkflowInteraction();

    public Task<bool> ConfirmGameClientFileTaskAsync
    (
        GameClientFileTaskKind kind
    )
    {
        RequireHost();
        return RequireHost().ConfirmGameClientFileTaskAsync(kind);
    }

    public Task ShowMessageAsync
    (
        LoginPresentationRequest request,
        LoginMessageKind         kind,
        LoginFailureSeverity     severity
    ) =>
        RequireHost().ShowLoginMessageAsync(request, kind, severity);

    public Task<bool> ConfirmAsync
    (
        LoginPresentationRequest request
    ) =>
        RequireHost().ConfirmLoginAsync(request);

    private MainWindowViewModel RequireHost() =>
        Host ?? throw new InvalidOperationException("登录呈现器尚未绑定主窗口视图模型");

    private static LoginCardType ToCardType
    (
        LoginFlowCard card
    ) =>
        card switch
        {
            LoginFlowCard.MainPage   => LoginCardType.MainPage,
            LoginFlowCard.ScanQRCode => LoginCardType.ScanQRCode,
            LoginFlowCard.Logining   => LoginCardType.Logining,
            LoginFlowCard.Dashboard  => LoginCardType.Dashboard,
            _                        => throw new ArgumentOutOfRangeException(nameof(card), card, "未知登录卡片")
        };

    private static LoginFlowCard ToFlowCard
    (
        LoginCardType card
    ) =>
        card switch
        {
            LoginCardType.MainPage   => LoginFlowCard.MainPage,
            LoginCardType.ScanQRCode => LoginFlowCard.ScanQRCode,
            LoginCardType.Logining   => LoginFlowCard.Logining,
            LoginCardType.Dashboard  => LoginFlowCard.Dashboard,
            _                        => LoginFlowCard.MainPage
        };
}
