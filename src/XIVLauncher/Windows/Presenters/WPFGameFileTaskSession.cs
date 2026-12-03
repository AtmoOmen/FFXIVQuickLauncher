using XIVLauncher.Application.GameClientFiles;
using XIVLauncher.Windows.Services;
using XIVLauncher.Windows.ViewModel;
using WpfApplication = System.Windows.Application;

namespace XIVLauncher.Windows.Presenters;

internal sealed class WPFGameFileTaskSession
(
    IUIDispatcher dispatcher
) : IGameFileTaskSession
{
    private GameClientFileTaskWindow?          window;
    private GameClientFileTaskWindowViewModel? viewModel;

    public void Show() =>
        dispatcher.Invoke
        (() =>
            {
                viewModel = new GameClientFileTaskWindowViewModel();
                window    = new GameClientFileTaskWindow(viewModel);

                if (WpfApplication.Current?.MainWindow is { IsVisible: true } owner)
                {
                    window.Owner         = owner;
                    window.ShowInTaskbar = false;
                }

                window.Show();
                window.Activate();
            }
        );

    public void ApplySnapshot
    (
        GameClientFileTaskSnapshot snapshot
    ) =>
        dispatcher.Invoke
        (() =>
            {
                if (viewModel == null)
                    return;

                viewModel.ApplySnapshot(snapshot);
            }
        );

    public void SetCancelHandler
    (
        Action? cancelHandler
    ) =>
        dispatcher.Invoke
        (() =>
            {
                if (viewModel == null)
                    return;

                viewModel.ActionRequested = action =>
                {
                    if (action != GameClientFileTaskWindowAction.Primary)
                        return;

                    cancelHandler?.Invoke();
                };
            }
        );

    public Task<GameClientFileTaskWindowAction> WaitForChoiceAsync
    (
        GameClientFileTaskSnapshot snapshot
    )
    {
        var actionSource = new TaskCompletionSource<GameClientFileTaskWindowAction>(TaskCreationOptions.RunContinuationsAsynchronously);

        dispatcher.Invoke
        (() =>
            {
                if (viewModel == null)
                {
                    actionSource.TrySetResult(GameClientFileTaskWindowAction.Close);
                    return;
                }

                viewModel.ActionRequested = action => actionSource.TrySetResult(action);
                viewModel.ApplySnapshot(snapshot);
            }
        );

        return actionSource.Task;
    }

    public async Task WaitForCloseAsync
    (
        GameClientFileTaskSnapshot snapshot
    ) =>
        await WaitForChoiceAsync(snapshot).ConfigureAwait(false);

    public ValueTask DisposeAsync()
    {
        dispatcher.Invoke
        (() =>
            {
                window?.Close();
                window    = null;
                viewModel = null;
            }
        );

        return ValueTask.CompletedTask;
    }
}
