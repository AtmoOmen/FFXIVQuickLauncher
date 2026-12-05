using System.IO;
using XIVLauncher.Application.GameClientFiles;
using XIVLauncher.Core.Utilities;
using XIVLauncher.GamePatch.Repair;
using XIVLauncher.Windows.Dialogs;
using XIVLauncher.Windows.Services;

namespace XIVLauncher.Windows.Presenters;

internal sealed class WPFGameFileTaskPresenter
(
    IUIDispatcher  dispatcher,
    IDialogService dialogService
) : IGameFileTaskPresenter
{
    public IGameFileTaskSession CreateSession() =>
        new WPFGameFileTaskSession(dispatcher);

    public Task<bool> EnsureGameFilesNotInUseAsync
    (
        DirectoryInfo     gamePath,
        Func<int, string> messageFactory
    ) =>
        TryYellOnGameFilesBeingOpenAsync(dialogService, gamePath, messageFactory);

    internal static async Task<bool> TryYellOnGameFilesBeingOpenAsync
    (
        IDialogService    dialogService,
        DirectoryInfo     gameRootPath,
        Func<int, string> messageGenerator
    )
    {
        try
        {
            var gamePath = Path.Combine(gameRootPath.FullName, "game");

            while (true)
            {
                var programs = FileLockDetector.GetLockingProcesses(GameRepairer.GetRelevantFiles(gamePath)).ToArray();
                if (programs.Length == 0)
                    return true;

                var description = string.Join
                (
                    Environment.NewLine,
                    programs.Select
                    (x =>
                        {
                            var process = x.Process;
                            if (process == null)
                                return $"{x.AppName} ({x.ProcessID})";

                            var pid     = x.ProcessID;
                            var exeName = process.MainModule?.ModuleName ?? "??";
                            var title   = process.MainWindowTitle;

                            return string.IsNullOrWhiteSpace(title) || title == x.AppName ?
                                       $"{x.AppName} ({pid}: {exeName})" :
                                       $"{x.AppName} ({pid}: {exeName}, \"{title}\")";
                        }
                    )
                );

                var result = await dialogService.ShowChoiceAsync
                             (
                                 messageGenerator(programs.Length),
                                 [
                                     new DialogButton<GameFileLockAction>(GameFileLockAction.Refresh, "刷新", DialogButtonRole.Primary, true),
                                     new DialogButton<GameFileLockAction>(GameFileLockAction.Ignore,  "忽略"),
                                     new DialogButton<GameFileLockAction>(GameFileLockAction.Cancel,  "取消", DialogButtonRole.Secondary, false, true)
                                 ],
                                 GameFileLockAction.Cancel,
                                 details: description,
                                 tone: DialogTone.Info
                             ).ConfigureAwait(true);

                switch (result)
                {
                    case GameFileLockAction.Refresh:
                        continue;

                    case GameFileLockAction.Ignore:
                        return true;

                    default:
                        return false;
                }
            }
        }
        catch (Exception)
        {
            // ignored
            return true;
        }
    }
}
