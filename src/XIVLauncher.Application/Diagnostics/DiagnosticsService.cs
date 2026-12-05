using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Serilog;
using XIVLauncher.Accounts;
using XIVLauncher.Core;
using XIVLauncher.Game;
using XIVLauncher.GamePatch.Integrity;
using XIVLauncher.GamePatch.Integrity.Models;
using XIVLauncher.Login.Models;
using XIVLauncher.Settings;

namespace XIVLauncher.Application.Diagnostics;

public sealed class DiagnosticsService
(
    AppPaths          appPaths,
    ISettingsStore    settingsStore,
    IAccountService   accountService,
    LauncherBuildInfo buildInfo
) : IDiagnosticsService
{
    private static readonly string[] LogFileNames =
    [
        "output.log",
        "patcher.log",
        "dalamud.log",
        "dalamud.injector.log",
        "dalamud.boot.log",
        "aria.log",
        "argReader.log"
    ];

    public void LogException
    (
        Exception exception,
        string    context
    )
    {
        try
        {
            var fixedContext = string.IsNullOrEmpty(context) ?
                                   null :
                                   context.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();

            var payload = new ExceptionPayload
            {
                Context = fixedContext!,
                When    = DateTime.Now,
                Info    = exception.ToString()
            };

            var encodedPayload = Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload)));
            Log.Information("LASTEXCEPTION:{EncodedPayload:l}", encodedPayload);
        }
        catch (Exception)
        {
            Log.Error("Could not print exception");
        }
    }

    public async Task<string> GetTroubleshootingJSONAsync
    (
        DirectoryInfo?    gamePath,
        CancellationToken cancellationToken = default
    )
    {
        var integrity = gamePath == null ?
                            IndexIntegrityResult.NoGame :
                            IndexIntegrityResult.Success;

        try
        {
            if (gamePath is not { Exists: true } || gamePath.GetDirectories().All(x => x.Name != "game"))
            {
                integrity = IndexIntegrityResult.NoGame;
            }
            else
            {
                var result = await GameIntegrityChecker.CompareIntegrityAsync(null, gamePath, true, cancellationToken).ConfigureAwait(false);

                integrity = result.CompareResult switch
                {
                    IntegrityCheckCompareResult.ReferenceFetchFailure => IndexIntegrityResult.ReferenceFetchFailure,
                    IntegrityCheckCompareResult.ReferenceNotFound     => IndexIntegrityResult.ReferenceNotFound,
                    IntegrityCheckCompareResult.Invalid               => IndexIntegrityResult.Failed,
                    _                                                 => integrity
                };
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            integrity = IndexIntegrityResult.Exception;
        }

        return BuildPayload(gamePath, integrity);
    }

    public string GetTroubleshootingJSONSnapshot
    (
        DirectoryInfo? gamePath
    )
    {
        var isInstalled = gamePath is { Exists: true } && gamePath.GetDirectories().Any(x => x.Name == "game");

        return BuildPayload
        (
            gamePath,
            isInstalled ?
                IndexIntegrityResult.Success :
                IndexIntegrityResult.NoGame
        );
    }

    private string BuildPayload
    (
        DirectoryInfo?       gamePath,
        IndexIntegrityResult integrity
    )
    {
        var ffxivVer    = GetVersion(gamePath, Repository.Ffxiv);
        var ffxivVerBck = GetVersion(gamePath, Repository.Ffxiv, true);
        var ex1Ver      = GetVersion(gamePath, Repository.Ex1);
        var ex1VerBck   = GetVersion(gamePath, Repository.Ex1, true);
        var ex2Ver      = GetVersion(gamePath, Repository.Ex2);
        var ex2VerBck   = GetVersion(gamePath, Repository.Ex2, true);
        var ex3Ver      = GetVersion(gamePath, Repository.Ex3);
        var ex3VerBck   = GetVersion(gamePath, Repository.Ex3, true);
        var ex4Ver      = GetVersion(gamePath, Repository.Ex4);
        var ex4VerBck   = GetVersion(gamePath, Repository.Ex4, true);
        var ex5Ver      = GetVersion(gamePath, Repository.Ex5);
        var ex5VerBck   = GetVersion(gamePath, Repository.Ex5, true);

        var settings = settingsStore.Settings;

        var payload = new TroubleshootingPayload
        {
            When = DateTime.Now,
            DalamudEnabled = settings.Dalamud.Enabled,
            DalamudLoadMethod = settings.Dalamud.LoadMethod,
            DalamudInjectionDelay = settings.Dalamud.InjectionDelayMS,
            EncryptArguments = settings.Game.EncryptArgumentsV2,
            LauncherVersion = buildInfo.Version,
            LauncherHash = buildInfo.GitHash,
            Official = buildInfo.IsOfficial,
            DpiAwareness = settings.Game.DPIAwareness,
            ObservedGameVersion = ffxivVer,
            ObservedEx1Version = ex1Ver,
            ObservedEx2Version = ex2Ver,
            ObservedEx3Version = ex3Ver,
            ObservedEx4Version = ex4Ver,
            ObservedEx5Version = ex5Ver,
            BckMatch = ffxivVer == ffxivVerBck && ex1Ver == ex1VerBck && ex2Ver == ex2VerBck && ex3Ver == ex3VerBck && ex4Ver == ex4VerBck && ex5Ver == ex5VerBck,
            IndexIntegrity = integrity
        };

        return JsonSerializer.Serialize(payload);
    }

    public async Task LogTroubleshootingAsync
    (
        DirectoryInfo?    gamePath,
        CancellationToken cancellationToken = default
    )
    {
        try
        {
            var troubleshootingJSON = await GetTroubleshootingJSONAsync(gamePath, cancellationToken).ConfigureAwait(false);
            var encodedPayload      = Convert.ToBase64String(Encoding.UTF8.GetBytes(troubleshootingJSON));
            Log.Information("TROUBLESHXLTING:{EncodedPayload:l}", encodedPayload);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not print troubleshooting");
        }
    }

    public async Task<TroubleshootingPackResult> CreatePackAsync
    (
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        Directory.CreateDirectory(appPaths.RoamingPath);

        var accountType  = accountService.CurrentAccount?.AccountType ?? settingsStore.Settings.Login.SelectedLoginType.ToAccountType(XIVAccountType.Sdo);
        var gamePath     = settingsStore.Settings.Game.GetGamePath(accountType);
        var troubleJSON  = await GetTroubleshootingJSONAsync(gamePath, cancellationToken).ConfigureAwait(false);
        var troubleBytes = Encoding.UTF8.GetBytes(troubleJSON);

        var outFile       = new FileInfo(Path.Combine(appPaths.RoamingPath, $"trouble-{DateTimeOffset.Now:yyyyMMddHHmmss}.tspack"));
        var collectedLogs = new List<string>();
        var skippedLogs   = new List<string>();

        await using (var archive = await ZipFile.OpenAsync(outFile.FullName, ZipArchiveMode.Create, cancellationToken).ConfigureAwait(false))
        {
            await using (var troubleEntry = await archive.CreateEntry("trouble.json").OpenAsync(cancellationToken).ConfigureAwait(false))
            {
                await troubleEntry.WriteAsync(troubleBytes, cancellationToken).ConfigureAwait(false);
            }

            foreach (var logFileName in LogFileNames)
            {
                var logFile = new FileInfo(Path.Combine(appPaths.RoamingPath, logFileName));
                await AddIfAvailableAsync(logFile, archive, collectedLogs, skippedLogs, cancellationToken).ConfigureAwait(false);
            }
        }

        outFile.Refresh();

        return new TroubleshootingPackResult(outFile.FullName, outFile.Length, collectedLogs, skippedLogs);
    }

    private static string GetVersion
    (
        DirectoryInfo? gamePath,
        Repository     repository,
        bool           isBackup = false
    ) =>
        gamePath == null ?
            string.Empty :
            repository.GetVer(gamePath, isBackup);

    private static async Task AddIfAvailableAsync
    (
        FileInfo          file,
        ZipArchive        archive,
        List<string>      collectedLogs,
        List<string>      skippedLogs,
        CancellationToken cancellationToken
    )
    {
        if (!file.Exists)
        {
            skippedLogs.Add($"{file.Name} 未找到");

            return;
        }

        try
        {
            await using var stream      = file.Open(FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var             entry       = archive.CreateEntry(file.Name);
            await using var entryStream = await entry.OpenAsync(cancellationToken).ConfigureAwait(false);
            await stream.CopyToAsync(entryStream, cancellationToken).ConfigureAwait(false);
            collectedLogs.Add(file.Name);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            skippedLogs.Add($"{file.Name} 读取失败: {ex.Message}");
        }
    }

    public string BuildEnvironmentSummary
    (
        string context
    )
    {
        var summary = new StringBuilder()
                      .Append("版本: ")
                      .Append(buildInfo.Version)
                      .Append("\nGit 哈希: ")
                      .Append(buildInfo.GitHash)
                      .Append("\n上下文: ")
                      .Append(context)
                      .Append("\n操作系统: ")
                      .Append(Environment.OSVersion)
                      .Append("\n64 位: ")
                      .Append(Environment.Is64BitProcess)
                      .Append("\n启用 Dalamud: ")
                      .Append(settingsStore.Settings.Dalamud.Enabled)
                      .Append("\n盛趣游戏路径: ")
                      .Append(settingsStore.Settings.Game.GamePath)
                      .Append("\nWeGame 游戏路径: ")
                      .Append(settingsStore.Settings.Game.WeGamePath);

#if DEBUG
        summary.Append("\n[调试模式]");
#endif

        return summary.ToString();
    }
}
