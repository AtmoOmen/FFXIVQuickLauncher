using System.IO;
using XIVLauncher.Application.GameClientFiles;
using XIVLauncher.Windows.Services;
using WpfApplication = System.Windows.Application;

namespace XIVLauncher.Windows.Presenters;

internal sealed class WPFGameFileTaskPresenter
(
    IUIDispatcher dispatcher
) : IGameFileTaskPresenter
{
    public IGameFileTaskSession CreateSession() =>
        new WPFGameFileTaskSession(dispatcher);

    public Task<bool> EnsureGameFilesNotInUseAsync
    (
        DirectoryInfo     gamePath,
        Func<int, string> messageFactory
    )
    {
        var completionSource = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        dispatcher.Invoke
        (() =>
            {
                try
                {
                    var owner = WpfApplication.Current?.MainWindow;
                    completionSource.TrySetResult(AppUtil.TryYellOnGameFilesBeingOpen(owner, gamePath, messageFactory));
                }
                catch (Exception ex)
                {
                    completionSource.TrySetException(ex);
                }
            }
        );

        return completionSource.Task;
    }
}
