using XIVLauncher.Windows.Dialogs;
using XIVLauncher.Windows.Services;

namespace XIVLauncher.Windows.Presenters;

internal static class DalamudRedistsDialog
{
    public static async Task ShowMissingRedistsWarningAsync
    (
        IDialogService         dialogService,
        IExternalLaunchService externalLaunchService,
        string                 title,
        string                 message
    )
    {
        var shouldOpenDownload = await dialogService.ShowChoiceAsync
                                 (
                                     message,
                                     [
                                         new DialogButton<bool>(true,  "前往下载", DialogButtonRole.Primary,   true),
                                         new DialogButton<bool>(false, "关闭",   DialogButtonRole.Secondary, false, true)
                                     ],
                                     false,
                                     title: title,
                                     tone: DialogTone.Warning
                                 ).ConfigureAwait(true);

        if (shouldOpenDownload)
            externalLaunchService.OpenURL(VC_REDIST_DOWNLOAD_URL);
    }

    #region 常量

    private const string VC_REDIST_DOWNLOAD_URL = "https://aka.ms/vs/17/release/vc_redist.x64.exe";

    #endregion
}
