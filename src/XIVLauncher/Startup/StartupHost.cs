using System.IO;
using System.Windows;
using System.Windows.Threading;
using CommandLine;
using Microsoft.Extensions.DependencyInjection;
using Serilog;
using Serilog.Events;
using Velopack;
using XIVLauncher.Accounts;
using XIVLauncher.Application.Diagnostics;
using XIVLauncher.Application.GameClientFiles;
using XIVLauncher.Application.GameLaunch;
using XIVLauncher.Application.Login;
using XIVLauncher.Application.News;
using XIVLauncher.Application.Update;
using XIVLauncher.Core;
using XIVLauncher.Core.Constants;
using XIVLauncher.Dalamud;
using XIVLauncher.Game;
using XIVLauncher.Login.Client;
using XIVLauncher.Login.Session;
using XIVLauncher.Login.WeGame;
using XIVLauncher.Login.Workflow;
using XIVLauncher.Settings;
using XIVLauncher.Support;
using XIVLauncher.Themes;
using XIVLauncher.Windows;
using XIVLauncher.Windows.Main;
using XIVLauncher.Windows.Presenters;
using XIVLauncher.Windows.Services;
using XIVLauncher.Windows.ViewModel;
using XIVLauncher.Windows.ViewModel.Main;
using XIVLauncher.Windows.ViewModel.Main.Models;
using XIVLauncher.Xaml;

namespace XIVLauncher.Startup;

/// <summary>
///     启动器组合根: 解析命令行、初始化日志与配置、装配依赖容器并驱动启动序列.
/// </summary>
internal sealed class StartupHost
(
    Dispatcher dispatcher
)
{
    private const string OFFICIAL_BUILD_ORIGIN = "AtmoOmen/FFXIVQuickLauncher";

    private static readonly string[] CommandLineArgs = Environment.GetCommandLineArgs();

    private CommandLineOptions commandLineOptions = new();

    public StartupContext Context { get; } = new();

    public IServiceProvider Services { get; private set; } = null!;

    public async Task RunAsync
    (
        CancellationToken cancellationToken = default
    )
    {
        var velopack = VelopackApp.Build();
#if RELEASE
        var restartedByUpdater = false;
        velopack.OnRestarted(_ => restartedByUpdater = true);
#endif
        velopack.Run();

        ParseCommandLine();

        var appPaths      = AppPaths.Create(commandLineOptions.RoamingPath);
        var settingsStore = InitializeLogging(appPaths);
        var uiSettings    = settingsStore.Settings.UI;
        dispatcher.Invoke(() => ThemeManager.Apply(uiSettings.AppearanceMode, uiSettings.Accent, uiSettings.CustomAccentColor));

        var patchPaths    = appPaths.WithPatchPath(settingsStore.Settings.Game.PatchPath);

        ApplyCommandLineOverrides(settingsStore);

        Services = BuildServices(patchPaths, settingsStore);

        cancellationToken.ThrowIfCancellationRequested();
        await InitializeAccountsAsync(settingsStore).ConfigureAwait(false);

        SubscribeExceptionLogging();
        ApplyStaticDependencies(patchPaths, settingsStore);

#if RELEASE
        cancellationToken.ThrowIfCancellationRequested();
        await RunLauncherUpdateAsync(restartedByUpdater, cancellationToken).ConfigureAwait(false);

        if (Context.IsRestartingForUpdate)
            return;
#endif

        cancellationToken.ThrowIfCancellationRequested();
        Services.GetRequiredService<IDalamudService>().RunUpdater();

        Log.Information("启动流程完成");
    }

    public MainWindow CreateMainWindow() =>
        Services.GetRequiredService<MainWindow>();

    private void ParseCommandLine()
    {
        try
        {
            var helpWriter = new StringWriter();
            var parser = new Parser
            (config =>
                {
                    config.HelpWriter             = helpWriter;
                    config.IgnoreUnknownArguments = true;
                }
            );
            var result = parser.ParseArguments<CommandLineOptions>(CommandLineArgs);

            if (result.Errors.Any())
                MessageBox.Show(helpWriter.ToString(), "帮助");

            commandLineOptions = result.Value ?? new();
        }
        catch (Exception ex)
        {
            MessageBox.Show
            (
                "无法解析命令行参数, 请反馈此问题\n\n" + ex.Message,
                AppBranding.LAUNCHER_TITLE,
                MessageBoxButton.OK,
                MessageBoxImage.Error
            );
            throw;
        }
    }

    private static JsonSettingsStore InitializeLogging
    (
        AppPaths appPaths
    )
    {
        try
        {
            LogInit.Setup(appPaths.LogPath, CommandLineArgs);

            Log.Information("========================================================");
            Log.Information("启动会话 (v{Version} - {Hash})", AppUtil.GetAssemblyVersion(), AppUtil.GetGitHash());

            var settingsStore = new JsonSettingsStore(appPaths);
            settingsStore.Load();

            if (LogInit.LevelSwitch != null && settingsStore.Settings.Advanced.EnableVerboseLog)
                LogInit.LevelSwitch.MinimumLevel = LogEventLevel.Verbose;

            if (LogInit.LevelSwitch != null)
                Log.Information("当前日志级别: {LevelSwitchMinimumLevel}", LogInit.LevelSwitch.MinimumLevel);
            else
                Log.Information("当前日志级别: 未初始化");

            return settingsStore;
        }
        catch (Exception ex)
        {
            MessageBox.Show
            (
                "无法设置日志记录, 请反馈此问题\n\n" + ex.Message,
                AppBranding.LAUNCHER_TITLE,
                MessageBoxButton.OK,
                MessageBoxImage.Error
            );
            throw;
        }
    }

    private void ApplyCommandLineOverrides
    (
        JsonSettingsStore settingsStore
    )
    {
        try
        {
            settingsStore.Update
            (settings =>
                {
                    settings.Advanced.EnableVerboseLog = false;

                    if (string.IsNullOrEmpty(commandLineOptions.AccountName))
                        return;

                    settings.Account.CurrentAccountID = commandLineOptions.AccountName;
                    Log.Verbose("账号覆盖: '{AccountName}'", commandLineOptions.AccountName);
                }
            );
        }
        catch (Exception ex)
        {
            Log.Error(ex, "无法应用命令行设置覆盖");
        }
    }

    private ServiceProvider BuildServices
    (
        AppPaths       appPaths,
        ISettingsStore settingsStore
    )
    {
        var services = new ServiceCollection();

        services.AddSingleton(dispatcher);
        services.AddSingleton(Context);
        services.AddSingleton(appPaths);
        services.AddSingleton(settingsStore);
        services.AddSingleton<IAccountSettingsStore>(serviceProvider => serviceProvider.GetRequiredService<ISettingsStore>());

        services.AddSingleton<AccountRepository>();
        services.AddSingleton<ICredentialService, CredentialService>();
        services.AddSingleton<IDeviceProfileService, DeviceProfileService>();
        services.AddSingleton<IAccountService, AccountService>();

        services.AddSingleton<ILoginClient, LoginClient>();
        services.AddSingleton<ILoginSessionService, LoginSessionService>();
        services.AddSingleton<IWeGameTokenCaptureCoordinator, WeGameTokenCaptureCoordinator>();
        services.AddSingleton<LoginWorkflowService>();
        services.AddSingleton<IGameLauncher, GameLauncher>();

        var buildOrigin = AppUtil.GetBuildOrigin() ?? string.Empty;

        services.AddSingleton
        (
            new LauncherBuildInfo
            (
                AppUtil.GetAssemblyVersion() ?? string.Empty,
                AppUtil.GetGitHash()         ?? string.Empty,
                buildOrigin,
                buildOrigin == OFFICIAL_BUILD_ORIGIN
            )
        );

        services.AddSingleton<IDiagnosticsService, DiagnosticsService>();

        services.AddSingleton(_ => CreateDalamudHostPaths(appPaths));
        services.AddSingleton(_ => CreateDalamudProgressSink());
        services.AddSingleton<IDalamudGameVersionProvider, AppDalamudGameVersionProvider>();
        services.AddSingleton<IDalamudTroubleshootingProvider, AppDalamudTroubleshootingProvider>();
        services.AddSingleton<IDalamudService, DalamudService>();

        services.AddSingleton<INewsService, NewsService>();
        services.AddSingleton<LauncherUpdateService>();
        services.AddSingleton<CompanionAppCoordinator>();
        services.AddSingleton<DalamudLaunchCoordinator>();
        services.AddSingleton<GameSessionBridgeCoordinator>();
        services.AddSingleton<GameUpdateMonitorService>();

        services.AddSingleton<GameFreshInstallHandler>();
        services.AddSingleton<GameRepairHandler>();
        services.AddSingleton<GameIntegrityCheckHandler>();
        services.AddSingleton<GameUpdateHandler>();
        services.AddSingleton<GameClientFileUseCase>();
        services.AddSingleton<IGameLaunchUseCase, GameLaunchUseCase>();
        services.AddSingleton<GameInjectionUseCase>();
        services.AddSingleton<ILoginUseCase, LoginUseCase>();

        services.AddSingleton<IUIDispatcher, UIDispatcher>();
        services.AddSingleton<DialogService>();
        services.AddSingleton<IDialogService>(serviceProvider => serviceProvider.GetRequiredService<DialogService>());
        services.AddSingleton<IExternalLaunchService, ExternalLaunchService>();
        services.AddSingleton<IShortcutService, ShortcutService>();

        services.AddSingleton<WPFLoginPresenter>();
        services.AddSingleton<ILoginPresenter>(serviceProvider => serviceProvider.GetRequiredService<WPFLoginPresenter>());
        services.AddSingleton<WPFGameLaunchPresenter>();
        services.AddSingleton<IGameLaunchPresenter>(serviceProvider => serviceProvider.GetRequiredService<WPFGameLaunchPresenter>());
        services.AddSingleton<IGameInjectionPresenter, WPFGameInjectionPresenter>();
        services.AddSingleton<IGameFileTaskPresenter, WPFGameFileTaskPresenter>();
        services.AddSingleton<WPFUpdatePresenter>();
        services.AddSingleton<IUpdatePresenter>(serviceProvider => serviceProvider.GetRequiredService<WPFUpdatePresenter>());

        services.AddSingleton
        (serviceProvider => new SettingsWindowViewModel
         (
             serviceProvider.GetRequiredService<ISettingsStore>(),
             serviceProvider.GetRequiredService<IAccountService>(),
             serviceProvider.GetRequiredService<ICredentialService>(),
             serviceProvider.GetRequiredService<IDialogService>(),
             serviceProvider.GetRequiredService<IExternalLaunchService>(),
             serviceProvider.GetRequiredService<AppPaths>()
         )
        );
        services.AddSingleton<DalamudStatusViewModel>();
        services.AddTransient<AdvancedSettingsViewModel>();
        services.AddSingleton<MainWindowViewModel>();
        services.AddSingleton
        (serviceProvider => new MainWindow
         (
             serviceProvider.GetRequiredService<MainWindowViewModel>(),
             serviceProvider.GetRequiredService<INewsService>(),
             serviceProvider.GetRequiredService<ISettingsStore>(),
             serviceProvider.GetRequiredService<IAccountService>(),
             serviceProvider
         )
        );

        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true });
    }

    private async Task InitializeAccountsAsync
    (
        JsonSettingsStore settingsStore
    )
    {
        var accountService = Services.GetRequiredService<IAccountService>();

        accountService.Load();

        var applyResult = await accountService.InitializeCredProviderAsync(settingsStore.Settings.Account.CredType).ConfigureAwait(false);
        Context.CredTypeApplyResult = applyResult;

        if (!applyResult.Succeeded)
            throw new InvalidOperationException(applyResult.UserMessage ?? "自动登录加密方式初始化失败");

        if (applyResult.WasFallbackApplied)
            settingsStore.Update(settings => settings.Account.CredType = applyResult.AppliedCredType);

        settingsStore.Save();
    }

    private void SubscribeExceptionLogging()
    {
        var diagnosticsService = Services.GetRequiredService<IDiagnosticsService>();

        SerilogEventSink.Instance.LogLine += (_, e) =>
        {
            if (e.Exception == null)
                return;

            diagnosticsService.LogException(e.Exception, e.Line);
        };
    }

    private static void ApplyStaticDependencies
    (
        AppPaths       appPaths,
        ISettingsStore settingsStore
    )
    {
        PreserveWindowPosition.SettingsStore = settingsStore;

        AccountSwitcherEntry.PathProvider = appPaths;
    }

#if RELEASE
    private async Task RunLauncherUpdateAsync
    (
        bool              restartedByUpdater,
        CancellationToken cancellationToken
    )
    {
        var updateService = Services.GetRequiredService<LauncherUpdateService>();
        var presenter = Services.GetRequiredService<WPFUpdatePresenter>();

        LauncherUpdateOutcome outcome;

        try
        {
            outcome = await updateService.RunAsync(restartedByUpdater, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            presenter.CloseDialog();
        }

        switch (outcome)
        {
            case LauncherUpdateOutcome.Restarting:
                Context.IsRestartingForUpdate = true;

                return;

            case LauncherUpdateOutcome.ExitRequested:
                Environment.Exit(0);

                return;
        }
    }
#endif

    private static DalamudHostPaths CreateDalamudHostPaths
    (
        AppPaths appPaths
    ) =>
        new
        (
            new DirectoryInfo(Path.Combine(appPaths.RoamingPath, "addon")),
            new DirectoryInfo(Path.Combine(appPaths.RoamingPath, "runtime")),
            new DirectoryInfo(Path.Combine(appPaths.RoamingPath, "webRuntimes", "cef")),
            new DirectoryInfo(Path.Combine(appPaths.RoamingPath, "dalamudAssets")),
            new DirectoryInfo(appPaths.RoamingPath),
            new DirectoryInfo(appPaths.RoamingPath),
            new DirectoryInfo(Environment.CurrentDirectory)
        );

    private static IDalamudProgressSink CreateDalamudProgressSink()
    {
        IDalamudProgressSink? progressSink = null;

        var ready = new TaskCompletionSource();

        var overlayThread = new Thread
        (() =>
            {
                var overlay = new LoadingDialog("正在更新 Dalamud 框架...", true);
                overlay.Hide();

                progressSink = new StartupDalamudProgressSink(overlay);
                ready.SetResult();

                Dispatcher.Run();
            }
        )
        {
            IsBackground = true,
            Name         = "DalamudOverlay"
        };

        overlayThread.SetApartmentState(ApartmentState.STA);
        overlayThread.Start();

        ready.Task.Wait();

        return progressSink!;
    }
}
