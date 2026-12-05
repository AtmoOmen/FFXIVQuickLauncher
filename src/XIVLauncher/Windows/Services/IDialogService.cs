using System.Windows;
using XIVLauncher.Accounts;
using XIVLauncher.Game.CompanionApp;
using XIVLauncher.Windows.Dialogs;

namespace XIVLauncher.Windows.Services;

internal interface IDialogService
{
    Task ShowInfoAsync
    (
        string            message,
        string?           title       = null,
        string?           details     = null,
        DialogToolActions toolActions = DialogToolActions.None,
        Window?           owner       = null
    );

    Task ShowWarningAsync
    (
        string            message,
        string?           title       = null,
        string?           details     = null,
        DialogToolActions toolActions = DialogToolActions.None,
        Window?           owner       = null
    );

    Task ShowErrorAsync
    (
        string            message,
        string?           title       = null,
        string?           details     = null,
        DialogToolActions toolActions = DialogToolActions.None,
        Window?           owner       = null
    );

    Task<bool> ConfirmAsync
    (
        string            message,
        string?           title         = null,
        string            confirmText   = "确定",
        string            cancelText    = "取消",
        DialogTone        tone          = DialogTone.Question,
        bool              isDestructive = false,
        DialogToolActions toolActions   = DialogToolActions.None,
        Window?           owner         = null
    );

    Task<TResult> ShowChoiceAsync<TResult>
    (
        string                               message,
        IReadOnlyList<DialogButton<TResult>> buttons,
        TResult                              cancelResult,
        string?                              title       = null,
        string?                              details     = null,
        DialogTone                           tone        = DialogTone.Question,
        DialogToolActions                    toolActions = DialogToolActions.None,
        Window?                              owner       = null
    );

    Task ShowExceptionAsync
    (
        Exception         exception,
        string            context,
        string?           userMessage = null,
        string?           title       = null,
        DialogToolActions toolActions = DialogToolActions.DiagnosticDefault,
        Window?           owner       = null
    );

    Task<TResult> ShowExceptionChoiceAsync<TResult>
    (
        Exception                            exception,
        string                               context,
        IReadOnlyList<DialogButton<TResult>> buttons,
        TResult                              cancelResult,
        string?                              userMessage = null,
        string?                              title       = null,
        DialogToolActions                    toolActions = DialogToolActions.DiagnosticDefault,
        Window?                              owner       = null
    );

    Task<string?> ShowTextInputAsync
    (
        string  message,
        string? title       = null,
        string  initialText = "",
        string? placeholder = null,
        bool    allowEmpty  = false,
        Window? owner       = null
    );

    bool ShowFirstTimeSetup(out bool wasCompleted);

    void ShowAdvancedSettings();

    CompanionAppConfiguration? ShowCompanionAppSetup(CompanionAppConfiguration? companionApp = null);

    bool ShowProfilePictureInput(XIVAccount account, out string? profileImagePath);

    bool ShowAccountDeviceProfileSettings(XIVAccount account);

    bool ShowSharedDeviceProfileSettings();

    void ShowChangelog(string version);
}
