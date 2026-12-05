using System.Windows;
using Microsoft.Win32;
using XIVLauncher.Accounts;
using XIVLauncher.Windows.Services;
using XIVLauncher.Windows.ViewModel;

namespace XIVLauncher.Windows;

public partial class AccountProfileWindow
{
    public string? ResultPath { get; private set; }

    private AccountProfileWindowViewModel ViewModel => (AccountProfileWindowViewModel)DataContext;

    private readonly IDialogService dialogService;

    internal AccountProfileWindow(XIVAccount account, IDialogService dialogService)
    {
        this.dialogService = dialogService;
        InitializeComponent();

        DataContext = new AccountProfileWindowViewModel();
        ViewModel.Load(account);
    }

    private async void BrowseButton_OnClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new OpenFileDialog
            {
                Title           = "选择头像文件",
                CheckFileExists = true,
                Multiselect     = false,
                Filter          = "头像文件|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.ico|图片文件|*.png;*.jpg;*.jpeg;*.bmp;*.gif|图标文件|*.ico|所有文件|*.*"
            };

            if (dialog.ShowDialog(this) != true)
                return;

            ViewModel.SetPreviewImage(dialog.FileName);
        }
        catch (Exception ex)
        {
            await dialogService.ShowErrorAsync($"无法加载所选头像文件。\n{ex.Message}", "设置头像", owner: this);
        }
    }

    private void ClearButton_OnClick(object sender, RoutedEventArgs e) =>
        ViewModel.ClearPreviewImage();

    private void ConfirmButton_OnClick(object sender, RoutedEventArgs e)
    {
        ResultPath = ViewModel.SelectedFilePath;
        ViewModel.ApplyChanges();
        DialogResult = true;
    }
}
