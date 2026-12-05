using Microsoft.Extensions.DependencyInjection;
using XIVLauncher.Core;
using XIVLauncher.Settings;
using XIVLauncher.Windows.Services;
using XIVLauncher.Windows.ViewModel;

namespace XIVLauncher.Windows;

/// <summary>
///     Interaction logic for FirstTimeSetup.xaml
/// </summary>
public partial class FirstTimeSetup
{
    public bool WasCompleted { get; private set; }

    public FirstTimeSetup
    (
        ISettingsStore   settingsStore,
        AppPaths         appPaths,
        IServiceProvider services
    )
    {
        InitializeComponent();

        var viewModel = new FirstTimeSetupViewModel(services.GetRequiredService<DialogService>(), new ShortcutService(), settingsStore, appPaths);

        DataContext = viewModel;
        viewModel.CloseRequested += (_, _) =>
        {
            WasCompleted = viewModel.WasCompleted;
            Close();
        };
    }

    public static void CreateShortcut
    (
        string  directory,
        string  shortcutName,
        string  targetPath,
        string? description  = null,
        string? iconLocation = null
    ) =>
        new ShortcutService().CreateShortcut(directory, shortcutName, targetPath, description, iconLocation);

    public static string GetShortcutTargetFile(string path) =>
        new ShortcutService().GetShortcutTargetFile(path);
}
