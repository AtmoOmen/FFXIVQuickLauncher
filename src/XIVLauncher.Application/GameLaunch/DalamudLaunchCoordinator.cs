using Serilog;
using XIVLauncher.Core.Http;
using XIVLauncher.Dalamud;

namespace XIVLauncher.Application.GameLaunch;

public sealed class DalamudLaunchCoordinator
(
    IDalamudService dalamudService
)
{
    public DirectoryInfo RuntimeDirectory => dalamudService.Updater.Runtime;

    public DalamudSession CreateSession
    (
        DirectoryInfo     gamePath,
        DalamudLoadMethod loadMethod,
        int               injectionDelayMS,
        bool              noPlugins,
        bool              noThird
    ) =>
        dalamudService.CreateLauncher
        (
            gamePath,
            new DalamudLaunchOptions
            (
                loadMethod,
                injectionDelayMS,
                false,
                noPlugins,
                noThird
            )
        );

    public DalamudCompatibilityOutcome CheckCompatibility()
    {
        try
        {
            dalamudService.EnsureCompatibility();
            return new DalamudCompatibilityOutcome(true, null, DalamudCompatibilityFailureKind.None);
        }
        catch (IDalamudCompatibilityCheck.NoRedistsException ex)
        {
            Log.Error(ex, "[Dalamud] 未找到 Dalamud 所需的 Redists");
            return new DalamudCompatibilityOutcome
            (
                false,
                "Dalamud 需要安装 Microsoft Visual C++ 2015-2022 Redistributable, 请前往微软官网下载并安装",
                DalamudCompatibilityFailureKind.MissingRedists
            );
        }
        catch (IDalamudCompatibilityCheck.ArchitectureNotSupportedException ex)
        {
            Log.Error(ex, "[Dalamud] 不受支持的本地环境架构");
            return new DalamudCompatibilityOutcome
            (
                false,
                "Dalamud 仅支持 64 位 Windows\n若本机为 ARM 架构, 请检查是否已为 XIVLauncher 启用 64 位模拟器",
                DalamudCompatibilityFailureKind.UnsupportedArchitecture
            );
        }
    }

    public async Task<DalamudPrepareOutcome> TryUpdateAsync
    (
        DalamudSession session,
        DirectoryInfo  gamePath,
        bool           appendWAFStatusCodeHint
    )
    {
        try
        {
            dalamudService.RunUpdater();
            var dalamudStatus = await session.EnsureReadyAsync(gamePath).ConfigureAwait(false);
            return dalamudStatus == DalamudSession.DalamudInstallState.Ok ?
                       new DalamudPrepareOutcome(DalamudPrepareResult.Ok,     null) :
                       new DalamudPrepareOutcome(DalamudPrepareResult.Failed, null);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[Dalamud] 尝试更新 Dalamud 时发生错误");

            var ensurementErrorMessage = "下载 Dalamud 相关文件异常\n请检查本地网络连接, 或关闭杀毒软件\n";

            if (appendWAFStatusCodeHint                                                        &&
                ex.FindHTTPRequestException() is { StatusCode: not null } httpRequestException &&
                (int)httpRequestException.StatusCode is 403 or 444 or 522)
                ensurementErrorMessage = $"服务器错误: {httpRequestException.StatusCode}\n{httpRequestException.Message}\n{ensurementErrorMessage}";
            else
                ensurementErrorMessage = $"错误: {ex.Message}\n{ensurementErrorMessage}";

            return new DalamudPrepareOutcome(DalamudPrepareResult.Failed, ensurementErrorMessage);
        }
    }
}
