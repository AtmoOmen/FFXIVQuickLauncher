using XIVLauncher.Application.GameClientFiles;
using XIVLauncher.Login.Client;
using XIVLauncher.Login.Models;
using XIVLauncher.Login.Workflow;

namespace XIVLauncher.Application.Login;

public interface ILoginPresenter
{
    bool IsLoggingIn { get; set; }

    bool IsEnabled { get; set; }

    LoginFlowCard CurrentCard { get; }

    LoginType SelectedLoginType { get; }

    string Username { get; }

    string Password { get; }

    bool IsFastLogin { get; }

    bool IsTemporaryAccount { get; }

    string? SelectedTemporaryAreaID { get; }

    string? SelectedTemporaryAreaName { get; }

    bool IsReadWeGameInfo { get; }

    GameLaunchContext? CurrentGameLaunchContext { get; set; }

    void Invoke(Action action);

    void SwitchCard(LoginFlowCard card);

    void SetQrCodeExpired();

    void ResetQrCodeExpired();

    void ShowSnackbar(string message);

    void Activate();

    void ClearLoginMessage();

    void SetLoginMessage(string message);

    void UpdateDashboard(LoginResult loginResult);

    void RefreshGameVersion();

    void RefreshAccountSwitcher(string currentAccountID);

    void OnLoginFlowCompleted();

    ILoginWorkflowUI CreateWorkflowInteraction();

    Task<bool> ConfirmGameClientFileTaskAsync(GameClientFileTaskKind kind);

    Task ShowMessageAsync
    (
        LoginPresentationRequest request,
        LoginMessageKind         kind,
        LoginFailureSeverity     severity
    );

    Task<bool> ConfirmAsync(LoginPresentationRequest request);
}
