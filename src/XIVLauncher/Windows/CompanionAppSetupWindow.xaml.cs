using System.Windows;
using XIVLauncher.Game.CompanionApp;
using XIVLauncher.Windows.ViewModel;
using XIVLauncher.Xaml.Components;

namespace XIVLauncher.Windows;

public partial class CompanionAppSetupWindow
{
    public CompanionAppConfiguration? Result { get; private set; }

    private CompanionAppSetupWindowViewModel ViewModel => (CompanionAppSetupWindowViewModel)DataContext;

    public CompanionAppSetupWindow(CompanionAppConfiguration? companionApp = null)
    {
        InitializeComponent();

        DataContext = new CompanionAppSetupWindowViewModel();
        ViewModel.Load(companionApp);
    }

    private void ConfirmButton_Click(object sender, RoutedEventArgs e)
    {
        Result = ViewModel.BuildResult();
        Close();
    }
}
