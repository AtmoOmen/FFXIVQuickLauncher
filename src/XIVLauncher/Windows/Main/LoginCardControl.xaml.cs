using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using XIVLauncher.Settings;
using XIVLauncher.Windows.ViewModel.Main;
using XIVLauncher.Windows.ViewModel.Main.Models;

namespace XIVLauncher.Windows.Main;

/// <summary>
///     登录卡片壳层 UserControl, 组合各 Slide 子控件并转发事件
/// </summary>
public partial class LoginCardControl
{
    /// <summary>
    ///     暴露密码框供父窗口设置密码, 转发自 MainLoginSlide
    /// </summary>
    public PasswordBox LoginPassword => MainLogin.PasswordBox;

    /// <summary>
    ///     暴露账号列表供父窗口设置 ContextMenu DataContext, 转发自 AccountSwitcherSlide
    /// </summary>
    public ListView AccountListView => AccountSwitcher.ListView;

    /// <summary>
    ///     请求打开软件设置
    /// </summary>
    public event EventHandler? SettingsRequested;

    /// <summary>
    ///     请求切换账号 (由账号列表点击触发)
    /// </summary>
    public event EventHandler? AccountSwitchRequested;

    /// <summary>
    ///     请求复制账号字段到剪贴板
    /// </summary>
    public event EventHandler<string>? AccountFieldCopyRequested;

    /// <summary>
    ///     请求清除当前账号 (由用户名输入或登录方式变更触发)
    /// </summary>
    public event EventHandler? ClearCurrentAccountRequested;

    private DateTime appearancePopupClosedAt;
    private bool     appearanceOpenedByKeyboard;

    private MainWindowViewModel? ViewModel => DataContext as MainWindowViewModel;

    public LoginCardControl()
    {
        InitializeComponent();

        // 转发子控件事件
        MainLogin.ClearCurrentAccountRequested    += (_, e) => ClearCurrentAccountRequested?.Invoke(this, e);
        Dashboard.AccountFieldCopyRequested       += (_, e) => AccountFieldCopyRequested?.Invoke(this, e);
        AccountSwitcher.AccountSwitchRequested    += (_, e) => AccountSwitchRequested?.Invoke(this, e);
        AccountSwitcher.AccountFieldCopyRequested += (_, e) => AccountFieldCopyRequested?.Invoke(this, e);
    }

    // ── 工具栏 ──

    private void SettingsButton_OnClick
    (
        object          sender,
        RoutedEventArgs e
    ) =>
        SettingsRequested?.Invoke(this, e);

    private void AppearanceButton_OnPreviewMouseDown
    (
        object               sender,
        MouseButtonEventArgs e
    ) =>
        appearanceOpenedByKeyboard = false;

    private void AppearanceButton_OnPreviewKeyDown
    (
        object       sender,
        KeyEventArgs e
    )
    {
        if (e.Key is Key.Space or Key.Enter or Key.Return)
            appearanceOpenedByKeyboard = true;
    }

    private void AppearanceButton_OnClick
    (
        object          sender,
        RoutedEventArgs e
    )
    {
        if ((DateTime.Now - appearancePopupClosedAt).TotalMilliseconds < 180)
        {
            if (!appearanceOpenedByKeyboard)
                Keyboard.ClearFocus();

            return;
        }

        AppearancePopup.IsOpen = !AppearancePopup.IsOpen;
    }

    private void AppearancePopup_OnOpened
    (
        object?   sender,
        EventArgs e
    )
    {
        ViewModel?.Appearance.BeginEdit();

        if (appearanceOpenedByKeyboard)
        {
            var target = ViewModel?.Appearance.SelectedAppearanceMode switch
            {
                AppearanceMode.System => AppearanceSystemRadio,
                AppearanceMode.Light  => AppearanceLightRadio,
                _                     => AppearanceDarkRadio
            };

            Dispatcher.BeginInvoke(DispatcherPriority.Input, () => target.Focus());
        }
        else
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Input, () => AppearancePopupCard.Focus());
        }
    }

    private void AppearancePopup_OnPreviewKeyDown
    (
        object       sender,
        KeyEventArgs e
    )
    {
        if (e.Key != Key.Escape)
            return;

        AppearancePopup.IsOpen = false;
        RestoreFocusAfterAppearancePopupClosed();
        e.Handled = true;
    }

    private void AppearancePopup_OnClosed
    (
        object?   sender,
        EventArgs e
    )
    {
        appearancePopupClosedAt = DateTime.Now;
        ViewModel?.Appearance.DiscardAndRestore();

        if (!appearanceOpenedByKeyboard && AppearanceButton.IsKeyboardFocused)
            Keyboard.ClearFocus();
    }

    private void AppearanceSaveButton_OnClick
    (
        object          sender,
        RoutedEventArgs e
    )
    {
        if (ViewModel?.Appearance.TrySave() != true)
            return;

        AppearancePopup.IsOpen = false;
        RestoreFocusAfterAppearancePopupClosed();
    }

    private void AppearanceCancelButton_OnClick
    (
        object          sender,
        RoutedEventArgs e
    )
    {
        AppearancePopup.IsOpen = false;
        RestoreFocusAfterAppearancePopupClosed();
    }

    private void RestoreFocusAfterAppearancePopupClosed()
    {
        if (appearanceOpenedByKeyboard)
            AppearanceButton.Focus();
        else
            Keyboard.ClearFocus();
    }

    private void GameMaintenanceButton_OnClick
    (
        object          sender,
        RoutedEventArgs e
    )
    {
        if (sender is not Button { ContextMenu: { } contextMenu } button)
            return;

        contextMenu.PlacementTarget = button;
        contextMenu.IsOpen          = true;
    }

    // ── 卡片快捷键 ──

    private void Card_KeyDown
    (
        object       sender,
        KeyEventArgs e
    )
    {
        if (AppearancePopup.IsOpen)
            return;

        if (e.Key != Key.Enter && e.Key != Key.Return)
            return;

        if (ViewModel is not { IsLoggingIn: false, IsLaunchingGame: false, CurrentLoginCard: LoginCardType.MainPage } model ||
            !model.LoginPage.StartLoginCommand.CanExecute(null))
            return;

        model.LoginPage.StartLoginCommand.Execute(null);
    }
}
