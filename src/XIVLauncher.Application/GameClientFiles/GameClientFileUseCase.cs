using XIVLauncher.Game;
using XIVLauncher.Settings;

namespace XIVLauncher.Application.GameClientFiles;

public sealed class GameClientFileUseCase
{
    private readonly GameFreshInstallHandler   freshInstallHandler;
    private readonly GameIntegrityCheckHandler integrityCheckHandler;
    private readonly IGameFileTaskPresenter    presenter;
    private readonly GameRepairHandler         repairHandler;
    private readonly ISettingsStore            settingsStore;
    private readonly GameUpdateHandler         updateHandler;

    public GameClientFileUseCase
    (
        ISettingsStore            settingsStore,
        IGameFileTaskPresenter    presenter,
        GameUpdateHandler         updateHandler,
        GameRepairHandler         repairHandler,
        GameIntegrityCheckHandler integrityCheckHandler,
        GameFreshInstallHandler   freshInstallHandler
    )
    {
        this.settingsStore         = settingsStore;
        this.presenter             = presenter;
        this.updateHandler         = updateHandler;
        this.repairHandler         = repairHandler;
        this.integrityCheckHandler = integrityCheckHandler;
        this.freshInstallHandler   = freshInstallHandler;
    }

    public async Task<GameClientFileTaskResult> RunAsync
    (
        GameClientFileTaskKind kind,
        XIVAccountType         accountType,
        CancellationToken      cancellationToken = default
    )
    {
        var gamePath = settingsStore.Settings.Game.GetGamePath(accountType);

        await using var session = presenter.CreateSession();
        session.Show();

        return kind switch
        {
            GameClientFileTaskKind.Update         => await updateHandler.RunAsync(session, gamePath, cancellationToken).ConfigureAwait(false),
            GameClientFileTaskKind.Repair         => await repairHandler.RunAsync(session, gamePath, cancellationToken).ConfigureAwait(false),
            GameClientFileTaskKind.IntegrityCheck => await integrityCheckHandler.RunAsync(session, gamePath, cancellationToken).ConfigureAwait(false),
            GameClientFileTaskKind.FreshInstall   => await freshInstallHandler.RunAsync(session, gamePath, cancellationToken).ConfigureAwait(false),
            _                                     => throw new ArgumentOutOfRangeException(nameof(kind), kind, "未知客户端文件任务类型")
        };
    }
}
