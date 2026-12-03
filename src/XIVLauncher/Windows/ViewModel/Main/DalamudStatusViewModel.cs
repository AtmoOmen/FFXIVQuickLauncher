using System.Globalization;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using XIVLauncher.Dalamud;
using WpfApplication = System.Windows.Application;

namespace XIVLauncher.Windows.ViewModel.Main;

/// <summary>
///     Dalamud 更新状态展示与手动刷新命令
/// </summary>
internal sealed partial class DalamudStatusViewModel : ObservableObject
{
    private readonly IDalamudService         dalamudService;
    private readonly SettingsWindowViewModel settings;

    public DalamudStatusViewModel
    (
        IDalamudService         dalamudService,
        SettingsWindowViewModel settings
    )
    {
        this.dalamudService = dalamudService;
        this.settings       = settings;

        dalamudService.StatusChanged += OnStatusChanged;
    }

    [ObservableProperty]
    public partial string StatusText { get; set; } = string.Empty;

    [RelayCommand(CanExecute = nameof(CanRefreshDalamudInfo))]
    private void RefreshDalamudInfo() =>
        dalamudService.RunUpdater(true);

    private bool CanRefreshDalamudInfo() =>
        settings.EnableHooks && dalamudService.Updater.State != DalamudUpdater.DownloadState.Unknown;

    public void Detach() =>
        dalamudService.StatusChanged -= OnStatusChanged;

    public void RefreshStatus() =>
        UpdateStatusText();

    public void RefreshCommandState() =>
        RefreshDalamudInfoCommand.NotifyCanExecuteChanged();

    private void OnStatusChanged(DalamudStatusSnapshot _)
    {
        var dispatcher = WpfApplication.Current.Dispatcher;

        if (dispatcher == Dispatcher.CurrentDispatcher)
        {
            UpdateStatusText();
            return;
        }

        dispatcher.Invoke(UpdateStatusText);
    }

    private void UpdateStatusText()
    {
        var snapshot = dalamudService.GetStatusSnapshot();

        StatusText = snapshot.State switch
        {
            DalamudUpdater.DownloadState.Done => string.IsNullOrWhiteSpace(snapshot.Version) ?
                                                     "Dalamud 已就绪" :
                                                     $"Dalamud {snapshot.Version}",
            DalamudUpdater.DownloadState.NoIntegrity => "Dalamud 加载失败",
            _                                        => GetLoadingText(snapshot)
        };

        RefreshDalamudInfoCommand.NotifyCanExecuteChanged();
    }

    private static string GetLoadingText(DalamudStatusSnapshot snapshot)
    {
        if (snapshot.LoadingProgress is { } progress)
            return $"Dalamud 正在加载 {progress.ToString("0.##", CultureInfo.InvariantCulture)}%";

        return string.IsNullOrWhiteSpace(snapshot.LoadingDetail) ?
                   "Dalamud 正在加载" :
                   $"Dalamud {snapshot.LoadingDetail.TrimEnd('.')}";
    }
}
