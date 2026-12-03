using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using XIVLauncher.Accounts;
using XIVLauncher.Game.CompanionApp;

namespace XIVLauncher.Windows.Services;

internal sealed class DialogService
(
    IServiceProvider services,
    Window?          owner = null
) : IDialogService
{
    public MessageBoxResult ShowMessage(CustomMessageBox.Builder builder) =>
        builder.Show();

    public MessageBoxResult ShowMessage
    (
        string           text,
        string           caption,
        MessageBoxButton buttons              = MessageBoxButton.OK,
        MessageBoxImage  image                = MessageBoxImage.Asterisk,
        bool             showHelpLinks        = true,
        bool             showDiscordLink      = true,
        bool             showReportLinks      = false,
        bool             showOfficialLauncher = false,
        Window?          parentWindow         = null
    ) =>
        CustomMessageBox.Show
        (
            text,
            caption,
            buttons,
            image,
            showHelpLinks,
            showDiscordLink,
            showReportLinks,
            showOfficialLauncher,
            parentWindow ?? ResolveOwnerWindow()!
        );

    public string? ShowTextInput
    (
        string  text,
        string  caption,
        string  initialText,
        Window? parentWindow = null
    )
    {
        var builder = CustomMessageBox.Builder.NewFrom(text)
                                      .WithCaption(caption)
                                      .WithButtons(MessageBoxButton.OKCancel)
                                      .WithInputTextBox(initialText)
                                      .WithParentWindow(parentWindow ?? ResolveOwnerWindow()!);

        return builder.Show() == MessageBoxResult.OK ?
                   builder.InputTextBoxText :
                   null;
    }

    public bool ShowFirstTimeSetup
    (
        out bool wasCompleted
    )
    {
        var window = ActivatorUtilities.CreateInstance<FirstTimeSetup>(services);
        PrepareOwner(window);
        window.ShowDialog();
        wasCompleted = window.WasCompleted;

        return wasCompleted;
    }

    public void ShowAdvancedSettings()
    {
        var window = ActivatorUtilities.CreateInstance<AdvancedSettingsWindow>(services);
        PrepareOwner(window);
        window.ShowDialog();
    }

    public CompanionAppConfiguration? ShowCompanionAppSetup
    (
        CompanionAppConfiguration? companionApp = null
    )
    {
        var window = companionApp == null ?
                         ActivatorUtilities.CreateInstance<CompanionAppSetupWindow>(services) :
                         ActivatorUtilities.CreateInstance<CompanionAppSetupWindow>(services, companionApp);
        PrepareOwner(window);
        window.ShowDialog();

        return window.Result;
    }

    public bool ShowProfilePictureInput
    (
        XIVAccount  account,
        out string? profileImagePath
    )
    {
        var window = ActivatorUtilities.CreateInstance<AccountProfileWindow>(services, account);
        PrepareOwner(window);
        var dialogResult = window.ShowDialog();
        profileImagePath = window.ResultPath;

        return dialogResult == true;
    }

    public bool ShowAccountDeviceProfileSettings
    (
        XIVAccount account
    )
    {
        var window = new AccountDeviceProfileWindow
        (
            services.GetRequiredService<IAccountService>(),
            services.GetRequiredService<IDeviceProfileService>(),
            account
        );
        PrepareOwner(window);

        return window.ShowDialog() == true;
    }

    public bool ShowSharedDeviceProfileSettings()
    {
        var window = new AccountDeviceProfileWindow
        (
            services.GetRequiredService<IAccountService>(),
            services.GetRequiredService<IDeviceProfileService>(),
            null
        );
        PrepareOwner(window);

        return window.ShowDialog() == true;
    }

    public void ShowChangelog
    (
        string version
    )
    {
        var window = ActivatorUtilities.CreateInstance<ChangelogWindow>(services);
        PrepareOwner(window);
        window.UpdateVersion(version);
        window.ShowDialog();
    }

    private void PrepareOwner
    (
        Window window
    )
    {
        if (ResolveOwnerWindow() is { IsVisible: true } ownerWindow)
        {
            window.Owner         = ownerWindow;
            window.ShowInTaskbar = false;
        }
    }

    private Window? ResolveOwnerWindow()
    {
        if (owner == null)
            return null;

        var ownerWindow = owner;

        while (ownerWindow.Owner is { } parentOwner)
            ownerWindow = parentOwner;

        return ownerWindow.IsVisible ?
                   ownerWindow :
                   owner;
    }
}
