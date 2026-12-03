using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Serilog;
using XIVLauncher.Application.GameLaunch;
using XIVLauncher.Core.Utilities;
using XIVLauncher.Game;
using XIVLauncher.Settings;
using XIVLauncher.Windows.Services;

namespace XIVLauncher.Windows.ViewModel.Main;

internal sealed partial class InjectPageViewModel : ObservableObject
{
    private readonly IUIDispatcher           dispatcher;
    private readonly GameInjectionUseCase    gameInjectionUseCase;
    private readonly CompanionAppCoordinator companionAppCoordinator;
    private readonly ISettingsStore          settingsStore;
    private readonly SettingsWindowViewModel settings;
    private readonly Func<bool>              isLoggingInFunc;
    private readonly Action<string>          showLoadingDialogAction;
    private readonly Action                  hideLoadingDialogAction;
    private readonly Action                  activateWindowAction;
    private readonly Action                  requestReturnToLoginPageAction;
    private readonly HashSet<int>            autoInjectAttemptedProcessIds = [];

    private CancellationTokenSource? processRefreshCancelSource;
    private CancellationTokenSource? autoInjectDelayCancelSource;
    private Task?                    processRefreshTask;
    private int?                     pendingAutoInjectProcessID;

    public InjectPageViewModel
    (
        IUIDispatcher           dispatcher,
        GameInjectionUseCase    gameInjectionUseCase,
        CompanionAppCoordinator companionAppCoordinator,
        ISettingsStore          settingsStore,
        SettingsWindowViewModel settings,
        Func<bool>              isLoggingInFunc,
        Action<string>          showLoadingDialogAction,
        Action                  hideLoadingDialogAction,
        Action                  activateWindowAction,
        Action                  requestReturnToLoginPageAction
    )
    {
        this.dispatcher                     = dispatcher;
        this.gameInjectionUseCase           = gameInjectionUseCase;
        this.companionAppCoordinator        = companionAppCoordinator;
        this.settingsStore                  = settingsStore;
        this.settings                       = settings;
        this.isLoggingInFunc                = isLoggingInFunc;
        this.showLoadingDialogAction        = showLoadingDialogAction;
        this.hideLoadingDialogAction        = hideLoadingDialogAction;
        this.activateWindowAction           = activateWindowAction;
        this.requestReturnToLoginPageAction = requestReturnToLoginPageAction;

        FFXIVProcesses.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasAvailableProcesses));
            OnPropertyChanged(nameof(ProcessSelectionHint));
            InjectGameCommand.NotifyCanExecuteChanged();
            BringProcessForegroundCommand.NotifyCanExecuteChanged();
        };

        ReloadSettings();
    }

    [ObservableProperty]
    public partial string ReturnButtonText { get; set; } = "返回账号登录";

    public ObservableCollection<FFXIVProcess> FFXIVProcesses { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(InjectGameCommand))]
    [NotifyCanExecuteChangedFor(nameof(BringProcessForegroundCommand))]
    [NotifyPropertyChangedFor(nameof(CanOperateOnSelectedProcess))]
    public partial FFXIVProcess? SelectedProcess { get; set; }

    [ObservableProperty]
    public partial bool AutoInjectEnabled { get; set; }

    partial void OnAutoInjectEnabledChanged
    (
        bool value
    )
    {
        settingsStore.Update(settings => settings.Dalamud.ManualInjectAutoInjectEnabled = value);

        if (!value)
        {
            CancelPendingAutoInject();
            autoInjectAttemptedProcessIds.Clear();
        }

        SyncAutoInjectState();
    }

    [ObservableProperty]
    public partial decimal? ManualInjectDelayMs { get; set; }

    partial void OnManualInjectDelayMsChanged
    (
        decimal? value
    )
    {
        settingsStore.Update(settings => settings.Dalamud.ManualInjectDelayMs = value ?? 0);
        settings.ManualInjectDelayMs = value;
        SyncAutoInjectState();
    }

    public bool HasAvailableProcesses => FFXIVProcesses.Count > 0;

    public bool CanOperateOnSelectedProcess => SelectedProcess is { HasInjected: false };

    public string ProcessSelectionHint => HasAvailableProcesses ?
                                              "选择要注入的进程" :
                                              "未检测到游戏进程";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(InjectGameCommand))]
    public partial bool IsInjecting { get; private set; }

    partial void OnIsInjectingChanged(bool value) =>
        SyncAutoInjectState();

    public void ReloadSettings()
    {
        AutoInjectEnabled   = settingsStore.Settings.Dalamud.ManualInjectAutoInjectEnabled;
        ManualInjectDelayMs = settingsStore.Settings.Dalamud.ManualInjectDelayMs;
    }

    public void SetActive
    (
        bool isActive
    )
    {
        if (isActive)
        {
            StartRefreshFFXIVProcess();

            return;
        }

        StopRefreshFFXIVProcess(true);
    }

    public void StopRefreshing
    (
        bool clearCollection
    ) =>
        StopRefreshFFXIVProcess(clearCollection);

    public void RefreshCommandStates()
    {
        InjectGameCommand.NotifyCanExecuteChanged();
        BringProcessForegroundCommand.NotifyCanExecuteChanged();
        ReturnToLoginPageCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanInjectGame))]
    private void InjectGame() =>
        StartInject(SelectedProcess, false);

    private bool CanInjectGame() =>
        !isLoggingInFunc() && !IsInjecting && CanOperateOnSelectedProcess;

    [RelayCommand(CanExecute = nameof(CanBringProcessForeground))]
    private void BringProcessForeground()
    {
        if (SelectedProcess != null)
            PlatformHelpers.BringProcessForeground(SelectedProcess.ProcessID);
    }

    private bool CanBringProcessForeground() =>
        SelectedProcess != null;

    [RelayCommand(CanExecute = nameof(CanReturnToLoginPage))]
    private void ReturnToLoginPage() =>
        requestReturnToLoginPageAction();

    private bool CanReturnToLoginPage() =>
        !isLoggingInFunc();

    private void StartInject
    (
        FFXIVProcess? targetProcess,
        bool          isAutoInjection
    )
    {
        if (!dispatcher.CheckAccess())
        {
            dispatcher.Invoke(() => StartInject(targetProcess, isAutoInjection));

            return;
        }

        if (IsInjecting || targetProcess == null)
            return;

        CancelPendingAutoInject();

        if (!isAutoInjection)
            showLoadingDialogAction("注入中...");

        IsInjecting = true;

        Task.Run
        (async () =>
            {
                try
                {
                    if (targetProcess.HasInjected)
                    {
                        if (isAutoInjection)
                            return;

                        dispatcher.Invoke
                        (() =>
                             CustomMessageBox.Builder
                                             .NewFrom("选定进程已被注入")
                                             .WithButtons(MessageBoxButton.OK)
                                             .WithCaption("XIVLauncherCN (Soil)")
                                             .Show()
                        );

                        return;
                    }

                    if (!await gameInjectionUseCase.InjectGameAsync(targetProcess.ProcessID).ConfigureAwait(false))
                        return;

                    companionAppCoordinator.StartCompanionAppsUntilGameExit(targetProcess.ProcessID);

                    dispatcher.Invoke
                    (() =>
                        {
                            targetProcess.HasInjected = true;
                            OnPropertyChanged(nameof(CanOperateOnSelectedProcess));
                            InjectGameCommand.NotifyCanExecuteChanged();
                        }
                    );

                    if (isAutoInjection)
                        return;

                    var exitChoice = dispatcher.CheckAccess() ?
                                         PromptExitAfterInjection() :
                                         default;

                    if (!dispatcher.CheckAccess())
                    {
                        var completionSource = new TaskCompletionSource<MessageBoxResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                        dispatcher.Invoke(() => completionSource.TrySetResult(PromptExitAfterInjection()));
                        exitChoice = await completionSource.Task.ConfigureAwait(false);
                    }

                    if (exitChoice == MessageBoxResult.Yes)
                    {
                        Log.CloseAndFlush();
                        Environment.Exit(0);
                    }
                }
                catch (Exception ex)
                {
                    dispatcher.Invoke
                    (() =>
                         CustomMessageBox.Builder
                                         .NewFromUnexpectedException(ex, "InjectGame")
                                         .Show()
                    );
                }
                finally
                {
                    dispatcher.Invoke
                    (() =>
                        {
                            hideLoadingDialogAction();
                            IsInjecting = false;

                            if (!isAutoInjection)
                                activateWindowAction();
                        }
                    );
                }
            }
        );
    }

    private static MessageBoxResult PromptExitAfterInjection() =>
        CustomMessageBox.Builder
                        .NewFrom("注入完成, 是否要退出 XIVLauncherCN")
                        .WithButtons(MessageBoxButton.YesNo)
                        .WithCaption("XIVLauncherCN (Soil)")
                        .Show();

    private void CancelPendingAutoInject()
    {
        if (autoInjectDelayCancelSource == null)
            return;

        autoInjectDelayCancelSource.Cancel();
        autoInjectDelayCancelSource.Dispose();
        autoInjectDelayCancelSource = null;
        pendingAutoInjectProcessID  = null;
    }

    private void CleanupAutoInjectAttemptedProcesses()
        => AutoInjectProcessSelector.CleanupAttemptedProcessIDs(FFXIVProcesses, autoInjectAttemptedProcessIds);

    private bool CanAutoInject() =>
        AutoInjectEnabled && !isLoggingInFunc() && !IsInjecting;

    private void SyncAutoInjectState()
    {
        if (!CanAutoInject())
        {
            CancelPendingAutoInject();

            return;
        }

        var candidate = AutoInjectProcessSelector.FindNextCandidate(FFXIVProcesses, autoInjectAttemptedProcessIds);

        if (candidate == null)
        {
            CancelPendingAutoInject();

            return;
        }

        if (pendingAutoInjectProcessID == candidate.ProcessID)
            return;

        CancelPendingAutoInject();
        pendingAutoInjectProcessID  = candidate.ProcessID;
        autoInjectDelayCancelSource = new CancellationTokenSource();

        var autoInjectToken = autoInjectDelayCancelSource.Token;
        var delayMs         = Math.Max((int)ManualInjectDelayMs.GetValueOrDefault(0), 0);

        Task.Run
        (
            async () =>
            {
                try
                {
                    if (delayMs > 0)
                        await Task.Delay(delayMs, autoInjectToken).ConfigureAwait(false);

                    if (autoInjectToken.IsCancellationRequested)
                        return;

                    dispatcher.Invoke
                    (() =>
                        {
                            if (pendingAutoInjectProcessID != candidate.ProcessID || !CanAutoInject())
                                return;

                            var process = FFXIVProcesses.FirstOrDefault(p => p.ProcessID == candidate.ProcessID);

                            if (process is not { HasInjected: false })
                                return;

                            autoInjectAttemptedProcessIds.Add(process.ProcessID);
                            SelectedProcess = process;
                            StartInject(process, true);
                        }
                    );
                }
                catch (OperationCanceledException)
                {
                    // ignored
                }
                finally
                {
                    if (pendingAutoInjectProcessID == candidate.ProcessID)
                        pendingAutoInjectProcessID = null;
                }
            },
            autoInjectToken
        );
    }

    private void StartRefreshFFXIVProcess()
    {
        if (processRefreshTask is { IsCompleted: false })
            return;

        processRefreshCancelSource?.Dispose();
        processRefreshCancelSource = new();

        var processRefreshToken = processRefreshCancelSource.Token;
        processRefreshTask = Task.Run
        (
            async () =>
            {
                try
                {
                    while (!processRefreshToken.IsCancellationRequested)
                    {
                        var newProcesses = FFXIVProcess.GetGameProcess();
                        dispatcher.Invoke
                        (() =>
                            {
                                var selectedProcessID  = SelectedProcess?.ProcessID;
                                var incomingProcessMap = newProcesses.ToDictionary(p => p.ProcessID);

                                for (var index = FFXIVProcesses.Count - 1; index >= 0; index--)
                                {
                                    var existingProcess = FFXIVProcesses[index];

                                    if (incomingProcessMap.TryGetValue(existingProcess.ProcessID, out var duplicateProcess))
                                    {
                                        existingProcess.HasInjected = duplicateProcess.HasInjected;
                                        duplicateProcess.Dispose();
                                        incomingProcessMap.Remove(existingProcess.ProcessID);

                                        continue;
                                    }

                                    existingProcess.Dispose();
                                    FFXIVProcesses.RemoveAt(index);
                                }

                                foreach (var process in incomingProcessMap.Values)
                                    FFXIVProcesses.Add(process);

                                var nextSelectedProcess = selectedProcessID.HasValue ?
                                                              FFXIVProcesses.FirstOrDefault(p => p.ProcessID == selectedProcessID.Value) :
                                                              SelectedProcess;

                                SelectedProcess = nextSelectedProcess ?? FFXIVProcesses.FirstOrDefault();
                                OnPropertyChanged(nameof(CanOperateOnSelectedProcess));
                                InjectGameCommand.NotifyCanExecuteChanged();
                                CleanupAutoInjectAttemptedProcesses();
                                SyncAutoInjectState();
                            }
                        );

                        Log.Verbose("Refreshing Processes...");
                        await Task.Delay(1000, processRefreshToken).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException)
                {
                    // ignored
                }
            },
            processRefreshToken
        );
    }

    private void StopRefreshFFXIVProcess
    (
        bool clearCollection
    )
    {
        CancelPendingAutoInject();

        if (processRefreshCancelSource != null)
        {
            processRefreshCancelSource.Cancel();
            processRefreshCancelSource.Dispose();
            processRefreshCancelSource = null;
        }

        processRefreshTask = null;

        if (!clearCollection)
            return;

        foreach (var process in FFXIVProcesses)
            process.Dispose();

        autoInjectAttemptedProcessIds.Clear();
        FFXIVProcesses.Clear();
        SelectedProcess = null;
    }
}
