using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using Microsoft.Win32;
using XIVLauncher.Accounts;
using XIVLauncher.Windows.Services;
using XIVLauncher.Windows.ViewModel;
using XIVLauncher.Windows.ViewModel.Main.Services;

namespace XIVLauncher.Windows;

public partial class AccountDeviceProfileWindow
{
    private AccountDeviceProfileWindowViewModel ViewModel =>
        (AccountDeviceProfileWindowViewModel)DataContext;

    private const int CURRENT_EXCHANGE_FORMAT_VERSION = 1;

    private static readonly JsonSerializerOptions ExchangeJSONOptions = new()
    {
        WriteIndented               = true,
        PropertyNameCaseInsensitive = true,
        Encoder                     = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private Window? ownerWindow;

    private bool restoreWindowStateAfterOwnerRestore;

    private readonly IDialogService dialogService;

    internal AccountDeviceProfileWindow
    (
        IAccountService       accountService,
        IDeviceProfileService deviceProfileService,
        IDialogService        dialogService,
        XIVAccount?           account,
        bool                  isTemporaryAccount = false
    )
    {
        InitializeComponent();
        this.dialogService = dialogService;

        DataContext = new AccountDeviceProfileWindowViewModel(accountService, deviceProfileService, account, !isTemporaryAccount);
        Title       = ViewModel.WindowTitle;

        Loaded += (_, _) => AttachOwnerWindow();
        Closed += (_, _) => DetachOwnerWindow();
    }

    private void AttachOwnerWindow()
    {
        if (ReferenceEquals(ownerWindow, Owner))
            return;

        DetachOwnerWindow();
        ownerWindow = Owner;

        if (ownerWindow == null)
            return;

        ownerWindow.StateChanged += OwnerWindow_OnStateChanged;
        SyncWindowStateWithOwner();
    }

    private void DetachOwnerWindow()
    {
        if (ownerWindow == null)
            return;

        ownerWindow.StateChanged -= OwnerWindow_OnStateChanged;
        ownerWindow              =  null;
    }

    private void OwnerWindow_OnStateChanged(object? sender, EventArgs e) =>
        SyncWindowStateWithOwner();

    private void SyncWindowStateWithOwner()
    {
        if (ownerWindow == null)
            return;

        if (ownerWindow.WindowState == WindowState.Minimized)
        {
            restoreWindowStateAfterOwnerRestore = WindowState != WindowState.Minimized;
            WindowState                         = WindowState.Minimized;
            return;
        }

        if (!restoreWindowStateAfterOwnerRestore || WindowState != WindowState.Minimized)
            return;

        WindowState                         = WindowState.Normal;
        restoreWindowStateAfterOwnerRestore = false;
    }

    private async void RefreshAllButton_OnClick(object sender, RoutedEventArgs e)
    {
        try
        {
            ViewModel.RefreshAll();
        }
        catch (Exception ex)
        {
            await dialogService.ShowErrorAsync($"刷新整套设备信息失败。\n{ex.Message}", "设备信息设置", owner: this);
        }
    }

    private async void UseLocalMachineInfoButton_OnClick(object sender, RoutedEventArgs e)
    {
        try
        {
            ViewModel.UseLocalMachineInfo();
        }
        catch (Exception ex)
        {
            await dialogService.ShowErrorAsync($"应用本机设备信息失败。\n{ex.Message}", "设备信息设置", owner: this);
        }
    }

    private async void RefreshDeviceIDButton_OnClick(object sender, RoutedEventArgs e)
    {
        try
        {
            ViewModel.RefreshDeviceID();
        }
        catch (Exception ex)
        {
            await dialogService.ShowErrorAsync($"刷新设备 ID 失败。\n{ex.Message}", "设备信息设置", owner: this);
        }
    }

    private async void RefreshMacAddressButton_OnClick(object sender, RoutedEventArgs e)
    {
        try
        {
            ViewModel.RefreshMacAddress();
        }
        catch (Exception ex)
        {
            await dialogService.ShowErrorAsync($"刷新 MAC 地址失败。\n{ex.Message}", "设备信息设置", owner: this);
        }
    }

    private async void RefreshHostNameButton_OnClick(object sender, RoutedEventArgs e)
    {
        try
        {
            ViewModel.RefreshHostName();
        }
        catch (Exception ex)
        {
            await dialogService.ShowErrorAsync($"刷新主机名失败。\n{ex.Message}", "设备信息设置", owner: this);
        }
    }

    private async void CopyMacHashButton_OnClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(ViewModel.MacHash))
            {
                await dialogService.ShowWarningAsync("当前没有有效的 MAC 地址，无法生成 MAC 哈希。", "设备信息设置", owner: this);
                return;
            }

            if (!await ClipboardService.TrySetTextAsync(ViewModel.MacHash).ConfigureAwait(true))
                await dialogService.ShowErrorAsync("复制 MAC 哈希失败，剪贴板被占用。", "设备信息设置", owner: this);
        }
        catch (Exception ex)
        {
            await dialogService.ShowErrorAsync($"复制 MAC 哈希失败。\n{ex.Message}", "设备信息设置", owner: this);
        }
    }

    private async void CopyCasCidButton_OnClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(ViewModel.CasCid))
            {
                await dialogService.ShowWarningAsync("当前没有有效的 CASCID，无法生成 CASCID 哈希。", "设备信息设置", owner: this);
                return;
            }

            if (!await ClipboardService.TrySetTextAsync(ViewModel.CasCid).ConfigureAwait(true))
                await dialogService.ShowErrorAsync("复制 CASCID 失败，剪贴板被占用。", "设备信息设置", owner: this);
        }
        catch (Exception ex)
        {
            await dialogService.ShowErrorAsync($"复制 CASCID 失败。\n{ex.Message}", "设备信息设置", owner: this);
        }
    }

    private async void ImportButton_OnClick(object sender, RoutedEventArgs e)
    {
        try
        {
            ImportDeviceProfile();
        }
        catch (Exception ex)
        {
            await dialogService.ShowErrorAsync($"导入设备信息失败。\n{ex.Message}", "设备信息设置", owner: this);
        }
    }

    private async void ExportButton_OnClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await ExportDeviceProfileAsync();
        }
        catch (Exception ex)
        {
            await dialogService.ShowErrorAsync($"导出设备信息失败。\n{ex.Message}", "设备信息设置", owner: this);
        }
    }

    private async void CreatePresetButton_OnClick(object sender, RoutedEventArgs e)
    {
        try
        {
            ViewModel.CreatePreset();
        }
        catch (Exception ex)
        {
            await dialogService.ShowErrorAsync($"新增预设失败。\n{ex.Message}", "设备信息设置", owner: this);
        }
    }

    private async void DeletePresetButton_OnClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(ViewModel.SelectedPresetID))
            {
                await dialogService.ShowWarningAsync("请先选择要删除的预设。", "设备信息设置", owner: this);
                return;
            }

            var confirmed = await dialogService.ConfirmAsync
                            (
                                $"确认删除当前选中的预设“{ViewModel.PresetRemark}”吗？",
                                "设备信息设置",
                                "删除",
                                isDestructive: true,
                                owner: this
                            );

            if (!confirmed)
                return;

            ViewModel.DeletePreset();
        }
        catch (Exception ex)
        {
            await dialogService.ShowErrorAsync($"删除预设失败。\n{ex.Message}", "设备信息设置", owner: this);
        }
    }

    private async void ConfirmButton_OnClick(object sender, RoutedEventArgs e)
    {
        try
        {
            ViewModel.Save();
            DialogResult = true;
        }
        catch (Exception ex)
        {
            await dialogService.ShowErrorAsync($"保存设备信息设置失败。\n{ex.Message}", "设备信息设置", owner: this);
        }
    }

    private void ImportDeviceProfile()
    {
        var dialog = new OpenFileDialog
        {
            Title           = $"导入{ViewModel.ProfileKindText}",
            CheckFileExists = true,
            Multiselect     = false,
            Filter          = "设备信息文件|*.json|所有文件|*.*"
        };

        if (dialog.ShowDialog(this) != true)
            return;

        var json = File.ReadAllText(dialog.FileName, Encoding.UTF8);
        var data = JsonSerializer.Deserialize<AccountDeviceProfileExchangeData>(json, ExchangeJSONOptions) ?? throw new InvalidOperationException("导入文件内容为空或格式无效。");

        if (data.Version != CURRENT_EXCHANGE_FORMAT_VERSION)
            throw new InvalidOperationException($"不支持的设备信息文件版本：{data.Version}。");

        ViewModel.Import
        (
            data.DynamicEnabled,
            data.PeriodicRefreshEnabled,
            data.RotationDays,
            data.DeviceID,
            data.MacAddress,
            data.HostName,
            data.GeneratedUTCTicks,
            data.PresetRemark
        );
    }

    private async Task ExportDeviceProfileAsync()
    {
        var dialog = new SaveFileDialog
        {
            Title           = $"导出{ViewModel.ProfileKindText}",
            AddExtension    = true,
            DefaultExt      = ".json",
            OverwritePrompt = true,
            FileName        = $"{SanitizeFileName(ViewModel.AccountDisplayName)}-{ViewModel.ProfileKindText}.json",
            Filter          = "设备信息文件|*.json|所有文件|*.*"
        };

        if (dialog.ShowDialog(this) != true)
            return;

        var json = JsonSerializer.Serialize(CreateExchangeData(), ExchangeJSONOptions);
        File.WriteAllText(dialog.FileName, json, new UTF8Encoding(false));

        await dialogService.ShowInfoAsync($"设备信息已导出。\n\n保存位置：{dialog.FileName}", "设备信息设置", owner: this);
    }

    private AccountDeviceProfileExchangeData CreateExchangeData() =>
        new()
        {
            Version                = CURRENT_EXCHANGE_FORMAT_VERSION,
            AccountDisplayName     = ViewModel.AccountDisplayName,
            ExportedAtUTC          = DateTimeOffset.UtcNow,
            DynamicEnabled         = ViewModel.DynamicEnabled,
            PeriodicRefreshEnabled = ViewModel.PeriodicRefreshEnabled,
            RotationDays           = ViewModel.RotationDays,
            GeneratedUTCTicks      = ViewModel.GeneratedUTCTicks,
            PresetRemark           = ViewModel.PresetRemark,
            DeviceID               = ViewModel.DeviceID,
            MacAddress             = ViewModel.MacAddress,
            HostName               = ViewModel.HostName
        };

    private static string SanitizeFileName(string fileName)
    {
        var invalidChars = Path.GetInvalidFileNameChars();
        var sanitized = new string
        (
            fileName.Trim().Select
            (ch => invalidChars.Contains(ch) ?
                       '_' :
                       ch
            ).ToArray()
        ).Trim();
        return string.IsNullOrWhiteSpace(sanitized) ?
                   "账号" :
                   sanitized;
    }

    private sealed class AccountDeviceProfileExchangeData
    {
        public int    Version            { get; init; }
        public string AccountDisplayName { get; init; } = string.Empty;

        [JsonPropertyName("ExportedAtUtc")]
        public DateTimeOffset ExportedAtUTC { get; init; }

        public bool DynamicEnabled         { get; init; }
        public bool PeriodicRefreshEnabled { get; init; }
        public int  RotationDays           { get; init; }

        [JsonPropertyName("GeneratedUtcTicks")]
        public long GeneratedUTCTicks { get; init; }

        public string PresetRemark { get; init; } = string.Empty;

        [JsonPropertyName("DeviceId")]
        public string DeviceID { get; init; } = string.Empty;

        public string MacAddress { get; init; } = string.Empty;
        public string HostName   { get; init; } = string.Empty;
    }
}
