using System.Collections.Concurrent;
using System.Diagnostics;
using Serilog;
using XIVLauncher.Game.CompanionApp;
using XIVLauncher.Settings;

namespace XIVLauncher.Application.GameLaunch;

public sealed class CompanionAppCoordinator
(
    ISettingsStore settingsStore
)
{
    private readonly ConcurrentDictionary<int, CompanionAppManager> companionAppManagers = [];

    public CompanionAppManager? StartCompanionApps
    (
        int gamePID
    )
    {
        var companionAppManager = new CompanionAppManager();

        if (!companionAppManagers.TryAdd(gamePID, companionAppManager))
        {
            Log.Information("伴随程序已随游戏进程启动: {GamePid}", gamePID);
            return null;
        }

        try
        {
            settingsStore.Settings.CompanionApp.CompanionAppList ??= [];

            var companionApps = settingsStore.Settings.CompanionApp.CompanionAppList
                                             .Where(entry => entry is { IsEnabled: true })
                                             .Select(entry => entry.CompanionApp)
                                             .ToList();

            companionAppManager.Start(companionApps);
            return companionAppManager;
        }
        catch
        {
            StopCompanionApps(gamePID, companionAppManager);
            throw;
        }
    }

    public void StopCompanionApps
    (
        int                  gamePID,
        CompanionAppManager? companionAppManager
    )
    {
        if (companionAppManager == null)
            return;

        if (!companionAppManagers.TryGetValue(gamePID, out var currentCompanionAppManager) || !ReferenceEquals(currentCompanionAppManager, companionAppManager))
            return;

        if (!companionAppManagers.TryRemove(gamePID, out _))
            return;

        companionAppManager.Stop();
    }

    public void StartCompanionAppsUntilGameExit
    (
        int gamePID
    )
    {
        var companionAppManager = StartCompanionApps(gamePID);

        if (companionAppManager == null)
            return;

        _ = Task.Run
        (async () =>
            {
                try
                {
                    using var process = Process.GetProcessById(gamePID);
                    await process.WaitForExitAsync().ConfigureAwait(false);
                }
                catch (ArgumentException)
                {
                    // ignored
                }
                catch (InvalidOperationException)
                {
                    // ignored
                }
                catch (Exception ex)
                {
                    Log.Error(ex, "等待游戏进程退出时发生错误: {GamePid}", gamePID);
                }
                finally
                {
                    StopCompanionApps(gamePID, companionAppManager);
                }
            }
        );
    }
}
