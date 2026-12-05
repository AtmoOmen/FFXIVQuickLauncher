using System.Runtime.CompilerServices;
using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using XIVLauncher.Accounts;
using XIVLauncher.Application.Diagnostics;
using XIVLauncher.Core.Constants;
using XIVLauncher.Game.CompanionApp;
using XIVLauncher.Settings;
using XIVLauncher.Windows.Dialogs;
using XIVLauncher.Windows.ViewModel.Dialogs;
using WpfApplication = System.Windows.Application;

namespace XIVLauncher.Windows.Services;

internal sealed class DialogService
(
    IServiceProvider       services,
    IUIDispatcher          dispatcher,
    IDiagnosticsService    diagnosticsService,
    ISettingsStore         settingsStore,
    IExternalLaunchService externalLaunchService
) : IDialogService
{
    public Task ShowInfoAsync
    (
        string            message,
        string?           title       = null,
        string?           details     = null,
        DialogToolActions toolActions = DialogToolActions.None,
        Window?           owner       = null
    ) =>
        ShowAcknowledgeAsync(message, title, details, DialogTone.Info, toolActions, owner);

    public Task ShowWarningAsync
    (
        string            message,
        string?           title       = null,
        string?           details     = null,
        DialogToolActions toolActions = DialogToolActions.None,
        Window?           owner       = null
    ) =>
        ShowAcknowledgeAsync(message, title, details, DialogTone.Warning, toolActions, owner);

    public Task ShowErrorAsync
    (
        string            message,
        string?           title       = null,
        string?           details     = null,
        DialogToolActions toolActions = DialogToolActions.None,
        Window?           owner       = null
    ) =>
        ShowAcknowledgeAsync(message, title, details, DialogTone.Error, toolActions, owner);

    public Task<bool> ConfirmAsync
    (
        string            message,
        string?           title         = null,
        string            confirmText   = "确定",
        string            cancelText    = "取消",
        DialogTone        tone          = DialogTone.Question,
        bool              isDestructive = false,
        DialogToolActions toolActions   = DialogToolActions.None,
        Window?           owner         = null
    )
    {
        var confirmRole = isDestructive ?
                              DialogButtonRole.Destructive :
                              DialogButtonRole.Primary;

        return ShowChoiceAsync
        (
            message,
            [
                new DialogButton<bool>(true,  confirmText, confirmRole,                true),
                new DialogButton<bool>(false, cancelText,  DialogButtonRole.Secondary, false, true)
            ],
            false,
            title,
            null,
            tone,
            toolActions,
            owner
        );
    }

    public Task<TResult> ShowChoiceAsync<TResult>
    (
        string                               message,
        IReadOnlyList<DialogButton<TResult>> buttons,
        TResult                              cancelResult,
        string?                              title       = null,
        string?                              details     = null,
        DialogTone                           tone        = DialogTone.Question,
        DialogToolActions                    toolActions = DialogToolActions.None,
        Window?                              owner       = null
    ) =>
        RunOnUIThreadAsync(() => ShowChoice(message, buttons, cancelResult, title, details, tone, toolActions, owner));

    public Task ShowExceptionAsync
    (
        Exception         exception,
        string            context,
        string?           userMessage = null,
        string?           title       = null,
        DialogToolActions toolActions = DialogToolActions.DiagnosticDefault,
        Window?           owner       = null
    ) =>
        ShowAcknowledgeAsync
        (
            userMessage ?? DialogMessages.GENERIC_ERROR_EXPLANATION,
            title,
            BuildExceptionDetails(exception, context),
            DialogTone.Error,
            toolActions,
            owner
        );

    public Task<TResult> ShowExceptionChoiceAsync<TResult>
    (
        Exception                            exception,
        string                               context,
        IReadOnlyList<DialogButton<TResult>> buttons,
        TResult                              cancelResult,
        string?                              userMessage = null,
        string?                              title       = null,
        DialogToolActions                    toolActions = DialogToolActions.DiagnosticDefault,
        Window?                              owner       = null
    ) =>
        ShowChoiceAsync
        (
            userMessage ?? DialogMessages.GENERIC_ERROR_EXPLANATION,
            buttons,
            cancelResult,
            title,
            BuildExceptionDetails(exception, context),
            DialogTone.Error,
            toolActions,
            owner
        );

    public Task<string?> ShowTextInputAsync
    (
        string  message,
        string? title       = null,
        string  initialText = "",
        string? placeholder = null,
        bool    allowEmpty  = false,
        Window? owner       = null
    ) =>
        RunOnUIThreadAsync(() => ShowTextInput(message, title, initialText, placeholder, allowEmpty, owner));

    internal FatalExceptionChoice ShowFatalExceptionChoice
    (
        Exception exception,
        string    context
    ) =>
        RunOnUIThread
        (() => ShowChoice
         (
             $"发生未处理的异常：{exception.Message}",
             [
                 new DialogButton<FatalExceptionChoice>(FatalExceptionChoice.Restart, "重新启动", DialogButtonRole.Primary,   true),
                 new DialogButton<FatalExceptionChoice>(FatalExceptionChoice.Exit,    "退出",   DialogButtonRole.Secondary, false, true)
             ],
             FatalExceptionChoice.Exit,
             AppBranding.LAUNCHER_TITLE,
             BuildExceptionDetails(exception, context),
             DialogTone.Error,
             DialogToolActions.DiagnosticDefault,
             null
         )
        );

    internal string? ShowTextInputSync
    (
        string  message,
        string  title,
        string  initialText,
        Window? owner
    ) =>
        RunOnUIThread(() => ShowTextInput(message, title, initialText, null, true, owner));

    internal TResult ShowChoiceSync<TResult>
    (
        string                               message,
        IReadOnlyList<DialogButton<TResult>> buttons,
        TResult                              cancelResult,
        string?                              title,
        DialogTone                           tone,
        Window?                              owner
    ) =>
        RunOnUIThread(() => ShowChoice(message, buttons, cancelResult, title, null, tone, DialogToolActions.None, owner));

    internal void ShowErrorSync
    (
        string  message,
        Window? owner
    ) =>
        RunOnUIThread
        (() =>
            {
                ShowChoice
                (
                    message,
                    [new DialogButton<bool>(true, "确定", DialogButtonRole.Primary, true, true)],
                    false,
                    null,
                    null,
                    DialogTone.Error,
                    DialogToolActions.None,
                    owner
                );

                return true;
            }
        );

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
        var window = new AccountProfileWindow(account, this);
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
            this,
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
            this,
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

    private Task<bool> ShowAcknowledgeAsync
    (
        string            message,
        string?           title,
        string?           details,
        DialogTone        tone,
        DialogToolActions toolActions,
        Window?           owner
    ) =>
        RunOnUIThreadAsync
        (() =>
            {
                ShowChoice
                (
                    message,
                    [new DialogButton<bool>(true, "确定", DialogButtonRole.Primary, true, true)],
                    false,
                    title,
                    details,
                    tone,
                    toolActions,
                    owner
                );

                return true;
            }
        );

    private TResult ShowChoice<TResult>
    (
        string                               message,
        IReadOnlyList<DialogButton<TResult>> buttons,
        TResult                              cancelResult,
        string?                              title,
        string?                              details,
        DialogTone                           tone,
        DialogToolActions                    toolActions,
        Window?                              owner
    )
    {
        var     results  = new Dictionary<string, TResult>();
        var     options  = new List<DialogButtonOption>();
        string? cancelID = null;

        for (var index = 0; index < buttons.Count; index++)
        {
            var button = buttons[index];
            var id     = index.ToString();
            results[id] = button.Result;
            options.Add(new DialogButtonOption(id, button.Text, button.Role, button.IsDefault, button.IsCancel));

            if (button.IsCancel)
                cancelID = id;
        }

        var selected     = new StrongBox<string?>(cancelID);
        var hasCompleted = false;
        var window       = new StrongBox<MessageDialogWindow?>();
        var request = new MessageDialogRequest
        (
            string.IsNullOrWhiteSpace(title) ?
                AppBranding.LAUNCHER_TITLE :
                title,
            message,
            details,
            tone,
            options,
            cancelID,
            toolActions,
            owner
        );
        var viewModel = new MessageDialogViewModel
        (
            request,
            diagnosticsService,
            this,
            externalLaunchService,
            settingsStore,
            result =>
            {
                if (hasCompleted)
                    return;

                hasCompleted   = true;
                selected.Value = result;
                window.Value?.Close();
            }
        );
        window.Value = new MessageDialogWindow(viewModel);
        PrepareOwner(window.Value, owner);
        window.Value.ShowDialog();

        if (selected.Value != null && results.TryGetValue(selected.Value, out var choice))
            return choice;

        return cancelResult;
    }

    private static string? ShowTextInput
    (
        string  message,
        string? title,
        string  initialText,
        string? placeholder,
        bool    allowEmpty,
        Window? owner
    )
    {
        var result       = new StrongBox<string?>();
        var hasCompleted = false;
        var window       = new StrongBox<TextInputDialogWindow?>();
        var viewModel    = new StrongBox<TextInputDialogViewModel?>();
        var request = new TextInputDialogRequest
        (
            string.IsNullOrWhiteSpace(title) ?
                AppBranding.LAUNCHER_TITLE :
                title,
            message,
            initialText,
            placeholder,
            "确定",
            "取消",
            allowEmpty,
            owner
        );
        viewModel.Value = new TextInputDialogViewModel
        (
            request,
            confirmed =>
            {
                if (hasCompleted)
                    return;

                hasCompleted = true;

                if (confirmed)
                    result.Value = viewModel.Value!.InputText;

                window.Value?.Close();
            }
        );
        window.Value = new TextInputDialogWindow(viewModel.Value);
        PrepareOwner(window.Value, owner);
        window.Value.ShowDialog();

        return result.Value;
    }

    private string BuildExceptionDetails
    (
        Exception exception,
        string    context
    ) =>
        exception + "\n\n" + diagnosticsService.BuildEnvironmentSummary(context);

    private async Task<T> RunOnUIThreadAsync<T>
    (
        Func<T> action
    )
    {
        if (dispatcher.CheckAccess())
            return action();

        T result = default!;

        await dispatcher.InvokeAsync(() => result = action()).ConfigureAwait(false);

        return result;
    }

    private T RunOnUIThread<T>
    (
        Func<T> action
    )
    {
        if (dispatcher.CheckAccess())
            return action();

        T          result = default!;
        Exception? error  = null;
        dispatcher.Invoke
        (() =>
            {
                try
                {
                    result = action();
                }
                catch (Exception ex)
                {
                    error = ex;
                }
            }
        );

        return error == null ?
                   result :
                   throw error;
    }

    private static void PrepareOwner
    (
        Window  window,
        Window? explicitOwner = null
    )
    {
        if (ResolveOwnerWindow(window, explicitOwner) is { IsVisible: true } ownerWindow)
        {
            window.Owner                 = ownerWindow;
            window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            window.ShowInTaskbar         = false;
        }
    }

    private static Window? ResolveOwnerWindow
    (
        Window  window,
        Window? explicitOwner
    )
    {
        if (explicitOwner is { IsVisible: true } && !ReferenceEquals(explicitOwner, window))
            return explicitOwner;

        var application = WpfApplication.Current;

        if (application == null)
            return null;

        foreach (Window candidate in application.Windows)
        {
            if (ReferenceEquals(candidate, window))
                continue;

            if (candidate is { IsLoaded: true, IsVisible: true, IsActive: true })
                return candidate;
        }

        if (application.MainWindow is not { IsVisible: true } mainWindow)
            return null;

        return ReferenceEquals(mainWindow, window) ?
                   null :
                   mainWindow;
    }
}
