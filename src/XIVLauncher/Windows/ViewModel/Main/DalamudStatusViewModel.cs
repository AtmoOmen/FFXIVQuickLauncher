using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using XIVLauncher.Core.Utilities;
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
        var dispatcher = WpfApplication.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.HasShutdownStarted)
            return;

        if (dispatcher.CheckAccess())
        {
            UpdateStatusText();
            return;
        }

        dispatcher.BeginInvoke(UpdateStatusText);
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
        var detail = string.IsNullOrWhiteSpace(snapshot.LoadingDetail) ?
                         "正在加载" :
                         snapshot.LoadingDetail.TrimEnd('.');

        if (snapshot.LoadingProgress is { } progress)
            return $"Dalamud {detail} {progress.ToString("0.##", CultureInfo.InvariantCulture)}%";

        return snapshot.LoadingDownloaded > 0 ?
                   $"Dalamud {detail} {APIHelper.BytesToString(snapshot.LoadingDownloaded)}" :
                   $"Dalamud {detail}";
    }
}
