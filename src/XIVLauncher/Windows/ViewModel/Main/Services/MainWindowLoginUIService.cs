using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using Microsoft.Win32;
using XIVLauncher.Accounts;
using XIVLauncher.Login.Models;
using XIVLauncher.Login.WeGame;
using XIVLauncher.Login.Workflow;
using XIVLauncher.Settings;
using XIVLauncher.Windows.Dialogs;
using XIVLauncher.Windows.Services;

namespace XIVLauncher.Windows.ViewModel.Main.Services;

internal sealed class MainWindowLoginUIService
(
    DialogService      dialogService,
    Window             window,
    LoginPageViewModel loginPage,
    ISettingsStore     settingsStore,
    IAccountService    accountService
) : ILoginWorkflowUI
{
    public void ShowQRCode
    (
        byte[] qrBytes
    ) =>
        window.Dispatcher.Invoke
        (() =>
            {
                loginPage.QRCodeBitmapImage = qrBytes.ToBitmapImage();
                loginPage.IsQrCodeExpired   = false;
            }
        );

    public void ShowVerificationCode
    (
        string code
    ) =>
        window.Dispatcher.Invoke(() => loginPage.LoginMessage = $"确认码: {code}");

    public void ShowLoginMessage
    (
        string message
    ) =>
        window.Dispatcher.Invoke(() => loginPage.LoginMessage = message);

    public string? PromptTextInput
    (
        string text,
        string caption,
        string initialText
    ) =>
        window.Dispatcher.Invoke(() => dialogService.ShowTextInputSync(text, caption, initialText, window));

    public string? PromptCaptchaInput
    (
        LoginCaptchaChallenge challenge
    ) =>
        window.Dispatcher.Invoke
        (() =>
            {
                var dialog = new CaptchaInputWindow(challenge, dialogService);

                if (window.IsVisible)
                {
                    dialog.Owner         = window;
                    dialog.ShowInTaskbar = false;
                }

                return dialog.ShowDialog() == true ?
                           dialog.ResultText :
                           null;
            }
        );

    public NewAccountDeviceProfileChoice PromptNewAccountDeviceProfileChoice() =>
        PromptDeviceProfileChoice("检测到新账号首次登录，需先确认本次使用的设备信息");

    public NewAccountDeviceProfileChoice PromptQRCodeDeviceProfileChoice() =>
        PromptDeviceProfileChoice("扫码登录前需先确认本次使用的设备信息");

    public bool ConfigureTemporaryAccountDeviceProfile
    (
        XIVAccount            account,
        IDeviceProfileService deviceProfileService
    ) =>
        window.Dispatcher.Invoke(() => ShowTemporaryAccountDeviceProfileSettings(account, deviceProfileService));

    public void ShowError
    (
        string message
    ) =>
        dialogService.ShowErrorSync(message, window);

    public string? GetSavedWeGamePath() =>
        settingsStore.Settings.Game.WeGamePath?.FullName;

    public void SaveWeGamePath
    (
        string path
    )
    {
        settingsStore.Settings.Game.WeGamePath = new DirectoryInfo(path);
        settingsStore.Save();
    }

    public string? PromptWeGameInstallDirectory
    (
        string? currentPath
    ) =>
        window.Dispatcher.Invoke
        (() =>
            {
                var dialog = new OpenFolderDialog
                {
                    Multiselect = false,
                    Title       = "请选择 WeGame 版最终幻想 14 安装目录"
                };

                return dialog.ShowDialog(window) == true ?
                           dialog.FolderName :
                           null;
            }
        );

    public async Task<bool> TryElevatedCopyVersionDLLAsync
    (
        string            sourcePath,
        string            destinationPath,
        CancellationToken cancellationToken
    )
    {
        if (!await dialogService.ConfirmAsync
             (
                 "写入 WeGame 安装目录失败，需要管理员权限。\n点击“确定”后系统会弹出权限确认窗口，请同意继续。",
                 "WeGame 登录",
                 tone: DialogTone.Warning
             ).ConfigureAwait(true))
            return false;

        var escapedSource      = sourcePath.Replace("'", "''");
        var escapedDestination = destinationPath.Replace("'", "''");
        var copyScript         = $"Copy-Item -LiteralPath '{escapedSource}' -Destination '{escapedDestination}' -Force -ErrorAction Stop";
        var encodedCommand     = Convert.ToBase64String(Encoding.Unicode.GetBytes(copyScript));

        var startInfo = new ProcessStartInfo
        {
            FileName        = "powershell.exe",
            Arguments       = $"-NoProfile -NonInteractive -WindowStyle Hidden -EncodedCommand {encodedCommand}",
            Verb            = "runas",
            UseShellExecute = true,
            WindowStyle     = ProcessWindowStyle.Hidden
        };

        try
        {
            using var process = Process.Start(startInfo);

            if (process == null)
            {
                await dialogService.ShowErrorAsync("启动复制进程失败。").ConfigureAwait(true);
                return false;
            }

            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);

            if (process.ExitCode != 0 || !WeGameLoginCapturer.HashEquals(sourcePath, destinationPath))
            {
                await dialogService.ShowErrorAsync("复制 version.dll 失败，请稍后再试。").ConfigureAwait(true);
                return false;
            }

            return true;
        }
        catch (Win32Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }

    private NewAccountDeviceProfileChoice PromptDeviceProfileChoice
    (
        string message
    ) =>
        dialogService.ShowChoiceSync
        (
            message,
            [
                new DialogButton<NewAccountDeviceProfileChoice>(NewAccountDeviceProfileChoice.UseShared,           "使用共享设备信息", DialogButtonRole.Primary, true),
                new DialogButton<NewAccountDeviceProfileChoice>(NewAccountDeviceProfileChoice.ConfigurePerAccount, "配置账号设备信息"),
                new DialogButton<NewAccountDeviceProfileChoice>(NewAccountDeviceProfileChoice.Cancel,              "取消", DialogButtonRole.Secondary, false, true)
            ],
            NewAccountDeviceProfileChoice.Cancel,
            "设备信息",
            DialogTone.Question,
            window
        );

    private bool ShowTemporaryAccountDeviceProfileSettings
    (
        XIVAccount            account,
        IDeviceProfileService deviceProfileService
    )
    {
        var dialog = new AccountDeviceProfileWindow(accountService, deviceProfileService, dialogService, account, true);

        if (window.IsVisible)
        {
            dialog.Owner         = window;
            dialog.ShowInTaskbar = false;
        }

        return dialog.ShowDialog() == true;
    }
}
