using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using Microsoft.Extensions.DependencyInjection;
using Serilog;
using XIVLauncher.Accounts;
using XIVLauncher.Application.News;
using XIVLauncher.Login.WeGame;
using XIVLauncher.Settings;
using XIVLauncher.Windows.ViewModel.Main;
using XIVLauncher.Windows.ViewModel.Main.Services;
using XIVLauncher.Windows.Services;
using XIVLauncher.Xaml;

namespace XIVLauncher.Windows.Main;

/// <summary>
///     Interaction logic for MainWindow.xaml
/// </summary>
public partial class MainWindow
{
    private readonly INewsService     newsService;
    private readonly IServiceProvider services;
    private readonly ISettingsStore   settingsStore;

    private bool everShown;

    internal MainWindow
    (
        MainWindowViewModel viewModel,
        INewsService        newsService,
        ISettingsStore      settingsStore,
        IAccountService     accountService,
        IServiceProvider    services
    )
    {
        InitializeComponent();

        this.newsService   = newsService;
        this.settingsStore = settingsStore;
        this.services      = services;

        DataContext = viewModel;

        LoginCard.AccountListView.ContextMenu!.DataContext = viewModel.AccountSwitcher;

        viewModel.WorkflowInteractionFactory = () => new MainWindowLoginUIService
            (services.GetRequiredService<DialogService>(), this, viewModel.LoginPage, settingsStore, accountService);
        viewModel.IsWindowActive = () => Dispatcher.Invoke(() => IsVisible);

        viewModel.LoginPasswordDisplayRequested += password => LoginCard.LoginPassword.Password = password;
        viewModel.ActivateRequested += () => Dispatcher.Invoke
        (() =>
            {
                viewModel.GameUpdateMonitor.QueueCheck();
                newsService.RefreshOnActivate();

                Show();
                Activate();

                if (WindowState != WindowState.Normal)
                    WindowState = WindowState.Normal;

                Focus();
            }
        );
        viewModel.HideRequested     += () => Dispatcher.Invoke(Hide);
        viewModel.SnackbarRequested += message => Dispatcher.Invoke(() => CopySnackbar.MessageQueue?.Enqueue(message));

        newsService.HeadlinesUpdated += snapshot => Dispatcher.Invoke(() => NewsList.SetHeadlines(snapshot.Announcements, snapshot.Topics));
        newsService.LoadFailed       += message => Dispatcher.Invoke(() => NewsList.ShowError(message));
        newsService.BannersUpdated += banners => Dispatcher.Invoke
        (() =>
            {
                NewsCarousel.UpdateBanners(ToBannerBitmaps(banners));
                NewsCarousel.StartRotation();
            }
        );

        NewsCarousel.BannerClicked             += viewModel.OpenBanner;
        NewsList.NewsClicked                   += viewModel.OpenNews;
        NewsList.NewsCenterClicked             += viewModel.OpenNewsCenter;
        NewsList.RefreshRequested              += () => newsService.RefreshHeadlinesAsync();
        LoginCard.SettingsRequested            += OnSettingsRequested;
        LoginCard.AccountSwitchRequested       += OnAccountSwitchRequested;
        LoginCard.AccountFieldCopyRequested    += OnAccountFieldCopyRequested;
        LoginCard.ClearCurrentAccountRequested += OnClearCurrentAccountRequested;

        Closed       += MainWindow_OnClosed;
        Closed       += viewModel.OnWindowClosed;
        Closing      += viewModel.OnWindowClosing;
        StateChanged += (_, _) => UpdateBannerActivity();

        NewsList.ShowLoading();

        Title += " v" + AppUtil.GetAssemblyVersion();
    }

    private MainWindowViewModel Model => (MainWindowViewModel)DataContext;

    public async Task InitializeAsync()
    {
        Model.ApplyStartupDefaults();
        newsService.Start();

        if (!HasPlayableGamePath())
        {
            var setup = ActivatorUtilities.CreateInstance<FirstTimeSetup>(services);
            setup.ShowDialog();

            if (!setup.WasCompleted)
            {
                Environment.Exit(0);
                return;
            }

            Model.Settings.ReloadFromSettings();
        }

        Model.GameUpdateMonitor.Start();

        var shouldRestoreSavedSession = Model.CanRestoreSavedSession;
        var startupTask               = Task.Run(Model.RunStartupTasksAsync);

        if (shouldRestoreSavedSession)
            await startupTask;

        Log.Information("MainWindow initialized");

        Show();
        Activate();

        Model.ShowCredTypeRecoveryMessage();

        everShown =  true;
        Activated += (_, _) => Model.GameUpdateMonitor.QueueCheck();
    }

    protected override void OnSourceInitialized
    (
        EventArgs e
    )
    {
        base.OnSourceInitialized(e);

        try
        {
            PreserveWindowPosition.RestorePosition(this);

            Width  = 780;
            Height = 588;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Couldn't restore window position");
        }
    }

    private bool HasPlayableGamePath()
    {
        if (settingsStore.Settings.Game.GamePath?.Exists == true)
            return true;

        var weGamePath = settingsStore.Settings.Game.WeGamePath;
        if (weGamePath == null)
            return false;

        return WeGamePathValidator.IsValidGameRoot(weGamePath.FullName) &&
               WeGamePathValidator.IsValidSdologinDir(WeGamePathValidator.DeriveSdologinDir(weGamePath.FullName));
    }

    private static BitmapImage[] ToBannerBitmaps
    (
        IReadOnlyList<BannerImageData> banners
    )
    {
        var bitmaps = new BitmapImage[banners.Count];

        for (var index = 0; index < banners.Count; index++)
        {
            using var stream = new MemoryStream(banners[index].ImageBytes);

            var bitmapImage = new BitmapImage();
            bitmapImage.BeginInit();
            bitmapImage.StreamSource = stream;
            bitmapImage.CacheOption  = BitmapCacheOption.OnLoad;
            bitmapImage.EndInit();
            bitmapImage.Freeze();

            bitmaps[index] = bitmapImage;
        }

        return bitmaps;
    }

    private void OnAccountSwitchRequested
    (
        object?   sender,
        EventArgs e
    ) =>
        SuppressAccountSelectionTracking(Model.SwitchAccountFromSwitcher);

    private void SuppressAccountSelectionTracking
    (
        Action switchAction
    )
    {
        LoginCard.SuppressAccountSelectionTracking = true;

        try
        {
            switchAction();
        }
        finally
        {
            LoginCard.SuppressAccountSelectionTracking = false;
        }
    }

    private void OnAccountFieldCopyRequested
    (
        object? sender,
        string  text
    ) =>
        Model.CopyAccountField(text);

    private void OnClearCurrentAccountRequested
    (
        object?   sender,
        EventArgs e
    ) =>
        Model.ClearCurrentAccount();

    private void OnSettingsRequested
    (
        object?   sender,
        EventArgs e
    )
    {
        var window = new SettingsWindow(Model.Settings, services.GetRequiredService<IDialogService>())
        {
            Owner = this
        };

        window.ShowDialog();
    }

    private void UpdateBannerActivity()
    {
        if (IsVisible && WindowState != WindowState.Minimized)
            NewsCarousel.StartRotation();
        else
            NewsCarousel.SuspendRotation();
    }

    private void MainWindow_OnClosing
    (
        object          sender,
        CancelEventArgs e
    )
    {
        if (!everShown)
            return;

        try
        {
            PreserveWindowPosition.SaveWindowPosition(this);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Couldn't save window position");
        }
    }

    private void MainWindow_OnClosed
    (
        object?   sender,
        EventArgs e
    )
    {
        newsService.Stop();
        NewsCarousel.StopRotation();
    }
}
