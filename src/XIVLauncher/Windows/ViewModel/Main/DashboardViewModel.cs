using System.Diagnostics;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using XIVLauncher.Core.Constants;
using XIVLauncher.Login.Models;
using XIVLauncher.Windows.ViewModel.Main.Models;

namespace XIVLauncher.Windows.ViewModel.Main;

public sealed partial class DashboardViewModel
(
    Func<bool>                 isBusyFunc,
    Action<LoginAfterAction>   requestStartGameAction,
    Action                     requestSwitchAccountAction,
    Action                     requestOpenDeviceProfileAction,
    Action                     requestOpenAccountProfileAction,
    Func<string, string, Task> requestOpenAuthenticatedSiteAction
)
    : ObservableObject
{
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SwitchAccountCommand))]
    [NotifyCanExecuteChangedFor(nameof(StartGameCommand))]
    [NotifyCanExecuteChangedFor(nameof(StartGameNoDalamudCommand))]
    [NotifyCanExecuteChangedFor(nameof(StartGameNoPluginsCommand))]
    [NotifyCanExecuteChangedFor(nameof(StartGameNoThirdCommand))]
    [NotifyCanExecuteChangedFor(nameof(OpenDeviceProfileCommand))]
    [NotifyCanExecuteChangedFor(nameof(OpenAccountProfileCommand))]
    public partial bool IsSwitchingAccount { get; set; }

    [ObservableProperty]
    public partial string AccountName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string AccountDisplayName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool HasAccountRemark { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AccountProfileToolTip))]
    [NotifyPropertyChangedFor(nameof(DeviceProfileToolTip))]
    [NotifyCanExecuteChangedFor(nameof(OpenAccountProfileCommand))]
    [NotifyCanExecuteChangedFor(nameof(OpenDeviceProfileCommand))]
    public partial bool IsTemporarySession { get; set; }

    [ObservableProperty]
    public partial string TemporarySessionBadgeText { get; set; } = string.Empty;

    public string AccountProfileToolTip => IsTemporarySession ?
                                               "临时账号不支持编辑账号信息。" :
                                               "编辑账号信息";

    public string DeviceProfileToolTip => IsTemporarySession ?
                                              "临时账号不支持修改设备信息。" :
                                              "查看设备信息";

    [ObservableProperty]
    public partial ImageSource ProfileImage { get; set; } = AccountSwitcherEntry.GetDefaultProfileImage();

    [ObservableProperty]
    public partial string GameVersion { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StartGameButtonText))]
    public partial bool IsGameUpdateAvailable { get; set; }

    public string StartGameButtonText => IsGameUpdateAvailable ?
                                             "更新游戏" :
                                             "启动游戏";

    [RelayCommand(CanExecute = nameof(CanSwitchAccount))]
    private void StartGame() =>
        requestStartGameAction(LoginAfterAction.Start);

    [RelayCommand(CanExecute = nameof(CanSwitchAccount))]
    private void StartGameNoDalamud() =>
        requestStartGameAction(LoginAfterAction.StartWithoutDalamud);

    [RelayCommand(CanExecute = nameof(CanSwitchAccount))]
    private void StartGameNoPlugins() =>
        requestStartGameAction(LoginAfterAction.StartWithoutPlugins);

    [RelayCommand(CanExecute = nameof(CanSwitchAccount))]
    private void StartGameNoThird() =>
        requestStartGameAction(LoginAfterAction.StartWithoutThird);

    [RelayCommand(CanExecute = nameof(CanSwitchAccount))]
    private async Task SwitchAccount()
    {
        IsSwitchingAccount = true;
        await Task.Delay(100);
        requestSwitchAccountAction();
        IsSwitchingAccount = false;
    }

    private bool CanSwitchAccount() =>
        !IsSwitchingAccount && !isBusyFunc();

    private bool CanManageAccount() =>
        CanSwitchAccount() && !IsTemporarySession;

    public void RefreshCommandStates()
    {
        StartGameCommand.NotifyCanExecuteChanged();
        StartGameNoDalamudCommand.NotifyCanExecuteChanged();
        StartGameNoPluginsCommand.NotifyCanExecuteChanged();
        StartGameNoThirdCommand.NotifyCanExecuteChanged();
        OpenDeviceProfileCommand.NotifyCanExecuteChanged();
        OpenAccountProfileCommand.NotifyCanExecuteChanged();
        SwitchAccountCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanManageAccount))]
    private void OpenDeviceProfile() =>
        requestOpenDeviceProfileAction();

    [RelayCommand(CanExecute = nameof(CanManageAccount))]
    private void OpenAccountProfile() =>
        requestOpenAccountProfileAction();

    [RelayCommand]
    private Task OpenPayment() =>
        requestOpenAuthenticatedSiteAction(Links.SDO_PAYMENT_URL, SdoInfos.PAYMENT_APP_ID);

    [RelayCommand]
    private Task OpenShop() =>
        requestOpenAuthenticatedSiteAction(Links.SDO_SHOPPING_URL, SdoInfos.SHOPPING_APP_ID);

    [RelayCommand]
    private Task OpenGiftsStation() =>
        requestOpenAuthenticatedSiteAction(Links.SDO_GIFTS_STATION_URL, SdoInfos.PAYMENT_APP_ID);

    [RelayCommand]
    private Task OpenRisingStones() =>
        requestOpenAuthenticatedSiteAction
        (
            $"{Links.RISING_STONE_LOGIN_URL}?redirectUrl={Uri.EscapeDataString(Links.RISING_STONE_URL)}",
            SdoInfos.RISING_STONES_APP_ID
        );

    [RelayCommand]
    private Task OpenSupplyStation() =>
        requestOpenAuthenticatedSiteAction(Links.SDO_SUPPLY_STATION_URL, SdoInfos.APP_ID);

    [RelayCommand]
    private static void OpenExternalSite
    (
        string? url
    )
    {
        if (string.IsNullOrWhiteSpace(url))
            return;

        Process.Start
        (
            new ProcessStartInfo(url)
            {
                UseShellExecute = true
            }
        );
    }
}
