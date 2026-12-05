using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MaterialDesignThemes.Wpf;
using XIVLauncher.Application.Diagnostics;
using XIVLauncher.Core.Constants;
using XIVLauncher.Core.Utilities;
using XIVLauncher.Settings;
using XIVLauncher.Windows.Dialogs;
using XIVLauncher.Windows.Services;
using XIVLauncher.Windows.ViewModel.Main.Services;

namespace XIVLauncher.Windows.ViewModel.Dialogs;

internal sealed partial class MessageDialogViewModel : ObservableObject
{
    private readonly IDiagnosticsService      diagnosticsService;
    private readonly IDialogService           dialogService;
    private readonly IExternalLaunchService   externalLaunchService;
    private readonly ISettingsStore           settingsStore;
    private readonly MessageDialogRequest     request;
    private readonly Action<string?>          complete;
    private          CancellationTokenSource? copyFeedbackCancellation;

    public MessageDialogViewModel
    (
        MessageDialogRequest   request,
        IDiagnosticsService    diagnosticsService,
        IDialogService         dialogService,
        IExternalLaunchService externalLaunchService,
        ISettingsStore         settingsStore,
        Action<string?>        complete
    )
    {
        this.request               = request;
        this.diagnosticsService    = diagnosticsService;
        this.dialogService         = dialogService;
        this.externalLaunchService = externalLaunchService;
        this.settingsStore         = settingsStore;
        this.complete              = complete;

        Title   = request.Title;
        Message = request.Message;
        Details = request.Details ?? string.Empty;
        Tone    = request.Tone;

        HasDetails              = !string.IsNullOrWhiteSpace(request.Details);
        ShowCopyDetails         = request.ToolActions.HasFlag(DialogToolActions.CopyDetails);
        ShowPackTroubleshooting = request.ToolActions.HasFlag(DialogToolActions.PackTroubleshooting);
        ShowGitHubIssue         = request.ToolActions.HasFlag(DialogToolActions.GitHubIssue);
        ShowDiscord             = request.ToolActions.HasFlag(DialogToolActions.Discord);
        ShowOfficialLauncher    = request.ToolActions.HasFlag(DialogToolActions.OfficialLauncher);
        ShowIcon                = request.Tone != DialogTone.None;
        CopyDetailsText         = "复制详情";

        ApplyTone(request.Tone);

        foreach (var button in request.Buttons)
        {
            Buttons.Add
            (
                new DialogButtonItemViewModel
                (
                    button.ID,
                    button.Text,
                    button.Role,
                    button.IsDefault,
                    button.IsCancel,
                    complete
                )
            );
        }
    }

    public ObservableCollection<DialogButtonItemViewModel> Buttons { get; } = [];

    public string Title { get; }

    public string Message { get; }

    public string Details { get; }

    public DialogTone Tone { get; }

    public bool HasDetails { get; }

    public bool ShowCopyDetails { get; }

    public bool ShowPackTroubleshooting { get; }

    public bool ShowGitHubIssue { get; }

    public bool ShowDiscord { get; }

    public bool ShowOfficialLauncher { get; }

    public bool ShowIcon { get; }

    public PackIconKind IconKind { get; private set; }

    public Brush IconBrush { get; private set; } = Brushes.Transparent;

    [ObservableProperty]
    public partial string CopyDetailsText { get; set; }

    [ObservableProperty]
    public partial string PackTroubleshootingText { get; set; } = "打包日志";

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task CopyDetailsAsync()
    {
        copyFeedbackCancellation?.Cancel();

        var cancellation = new CancellationTokenSource();
        copyFeedbackCancellation = cancellation;
        var token = cancellation.Token;

        try
        {
            var copied = await ClipboardService.TrySetTextAsync(BuildCopyText(), token).ConfigureAwait(true);

            if (token.IsCancellationRequested)
                return;

            CopyDetailsText = copied ?
                                  "已复制" :
                                  "复制失败";

            await Task.Delay(1500, token).ConfigureAwait(true);
            CopyDetailsText = "复制详情";
        }
        catch (OperationCanceledException)
        {
            // ignored
        }
        finally
        {
            if (ReferenceEquals(copyFeedbackCancellation, cancellation))
                copyFeedbackCancellation = null;

            cancellation.Dispose();
        }
    }

    [RelayCommand]
    private async Task PackTroubleshootingAsync()
    {
        PackTroubleshootingText = "打包中...";

        try
        {
            var result      = await diagnosticsService.CreatePackAsync().ConfigureAwait(true);
            var description = BuildPackDescription(result);
            var open = await dialogService.ConfirmAsync
                       (
                           description,
                           "打包日志",
                           "打开位置",
                           "关闭",
                           DialogTone.Info
                       ).ConfigureAwait(true);

            if (open)
                Process.Start("explorer.exe", $"/select,\"{Path.GetFullPath(result.PackFullName)}\"");
        }
        catch (Exception ex)
        {
            await dialogService.ShowExceptionAsync
            (
                ex,
                "打包日志",
                "生成疑难排查包失败。",
                "打包日志",
                DialogToolActions.CopyDetails
            ).ConfigureAwait(true);
        }
        finally
        {
            PackTroubleshootingText = "打包日志";
        }
    }

    [RelayCommand]
    private void OpenGitHubIssue() =>
        externalLaunchService.OpenURL(Links.REPO_URL);

    [RelayCommand]
    private void OpenDiscord() =>
        externalLaunchService.OpenURL(Links.DISCORD_URL);

    [RelayCommand]
    private async Task OpenOfficialLauncherAsync()
    {
        var gamePath = settingsStore.Settings.Game.GamePath;

        if (gamePath == null || !GameHelpers.GetOfficialLauncherPath(gamePath).Exists)
        {
            await dialogService.ShowErrorAsync("未设置有效的游戏安装路径，XIVLauncher 无法启动官方启动器。").ConfigureAwait(true);

            return;
        }

        try
        {
            GameHelpers.StartOfficialLauncher(gamePath);
        }
        catch (Exception ex)
        {
            await dialogService.ShowExceptionAsync
            (
                ex,
                "启动官方启动器",
                "启动官方启动器失败。",
                "官方启动器",
                DialogToolActions.CopyDetails
            ).ConfigureAwait(true);

            return;
        }

        Environment.Exit(0);
    }

    [RelayCommand]
    private void Cancel() =>
        complete(request.CancelResultID);

    public void DisposeCopyFeedback() =>
        copyFeedbackCancellation?.Cancel();

    private void ApplyTone
    (
        DialogTone tone
    )
    {
        switch (tone)
        {
            case DialogTone.Error:
                IconKind  = PackIconKind.Error;
                IconBrush = Freeze(Color.FromRgb(0xDC, 0x26, 0x26));

                return;

            case DialogTone.Warning:
                IconKind  = PackIconKind.Alert;
                IconBrush = Freeze(Color.FromRgb(0xD9, 0x77, 0x06));

                return;

            case DialogTone.Question:
                IconKind  = PackIconKind.HelpCircle;
                IconBrush = Freeze(Color.FromRgb(0x02, 0x84, 0xC7));

                return;

            case DialogTone.Info:
                IconKind  = PackIconKind.Information;
                IconBrush = Freeze(Color.FromRgb(0x25, 0x63, 0xEB));

                return;

            default:
                return;
        }
    }

    private static SolidColorBrush Freeze
    (
        Color color
    )
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();

        return brush;
    }

    private string BuildCopyText()
    {
        var builder = new StringBuilder()
                      .Append(Title)
                      .Append("\n\n")
                      .Append(Message);

        if (HasDetails)
        {
            builder.Append("\n\n")
                   .Append(Details);
        }

        return builder.ToString();
    }

    private static string BuildPackDescription
    (
        TroubleshootingPackResult result
    )
    {
        var description = new StringBuilder()
                          .Append("已生成疑难排查包。")
                          .Append("\n\n位置: ")
                          .Append(result.PackFullName)
                          .Append("\n大小: ")
                          .Append(FormatBytes(result.FileSizeBytes));

        if (result.CollectedLogs.Count > 0)
        {
            description.Append("\n\n已收集\n")
                       .Append(string.Join("\n", result.CollectedLogs.Select(static fileName => $"- {fileName}")));
        }

        if (result.SkippedLogs.Count > 0)
        {
            description.Append("\n\n未纳入包内\n")
                       .Append(string.Join("\n", result.SkippedLogs.Select(static fileName => $"- {fileName}")));
        }

        return description.ToString();
    }

    private static string FormatBytes
    (
        long bytes
    )
    {
        string[] units = ["B", "KB", "MB", "GB"];
        double   size  = bytes;
        var      unit  = 0;

        while (size >= 1024 && unit < units.Length - 1)
        {
            size /= 1024;
            unit++;
        }

        return $"{size:0.##} {units[unit]}";
    }
}
