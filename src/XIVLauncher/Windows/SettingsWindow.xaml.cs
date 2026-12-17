using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Serilog;
using XIVLauncher.Core.Constants;
using XIVLauncher.Windows.Services;
using XIVLauncher.Windows.ViewModel;

namespace XIVLauncher.Windows;

/// <summary>
///     Interaction logic for SettingsControl.xaml
/// </summary>
public partial class SettingsWindow
{
    private SettingsWindowViewModel ViewModel => (SettingsWindowViewModel)DataContext;

    private readonly IDialogService dialogService;
    private          bool           isSaved;
    private          bool           isSaving;

    internal SettingsWindow(SettingsWindowViewModel viewModel, IDialogService dialogService)
    {
        this.dialogService = dialogService;
        viewModel.ReloadFromSettings();

        InitializeComponent();
        DataContext                                   = viewModel;
        CompanionAppListView.ContextMenu?.DataContext = viewModel;

        DiscordButton.Click += (_, _) => Process.Start(new ProcessStartInfo(Links.DISCORD_URL) { UseShellExecute = true });
    }

    private async void AcceptButton_Click(object sender, RoutedEventArgs e)
    {
        if (isSaving)
            return;

        isSaving  = true;
        IsEnabled = false;
        try
        {
            if (!await ViewModel.SaveToSettingsAsync())
                return;

            isSaved  = true;
            isSaving = false;
            Close();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "保存设置失败");
            isSaving  = false;
            IsEnabled = true;
            await dialogService.ShowWarningAsync($"保存设置失败：{ex.Message}", owner: this);
        }
        finally
        {
            isSaving  = false;
            IsEnabled = true;
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (isSaving)
        {
            e.Cancel = true;
            return;
        }

        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        if (!isSaved)
            ViewModel.RevertThemePreview();

        base.OnClosed(e);
    }

    private void CompanionAppListView_OnMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left ||
            FindAncestor<ButtonBase>((DependencyObject)e.OriginalSource) is not null)
            return;

        ViewModel.EditSelectedCompanionAppCommand.Execute(null);
    }

    private void CompanionAppListView_OnPreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (FindAncestor<ListViewItem>((DependencyObject)e.OriginalSource) is not { } listViewItem)
            return;

        CompanionAppListView.SelectedItem = listViewItem.DataContext;
        listViewItem.IsSelected           = true;
    }

    private void LicenseText_OnMouseUp(object sender, MouseButtonEventArgs e) =>
        ViewModel.OpenLicense();

    private void VersionLabel_OnMouseUp(object sender, MouseButtonEventArgs e) =>
        ViewModel.OpenChangelog();

    private void SharedDeviceProfileButton_Click(object sender, RoutedEventArgs e) =>
        ViewModel.OpenSharedDeviceProfile();

    private void FirstTimeSetupButton_Click(object sender, RoutedEventArgs e) =>
        ViewModel.OpenFirstTimeSetup();

    private static T? FindAncestor<T>(DependencyObject? current) where T : DependencyObject
    {
        do
        {
            if (current is T ancestor)
                return ancestor;

            current = VisualTreeHelper.GetParent(current!);
        }
        while (current != null);

        return null;
    }
}
