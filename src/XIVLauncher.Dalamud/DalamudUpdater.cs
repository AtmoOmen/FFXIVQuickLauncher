using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Serilog;
using XIVLauncher.Core.Constants;
using XIVLauncher.Core.Http;
using XIVLauncher.Game.Runtime;
using XIVLauncher.Core.Utilities;

namespace XIVLauncher.Dalamud;

public class DalamudUpdater
{
    public DirectoryInfo Runtime { get; }

    private DateTime? lastCompletionUTC;
    private Task?     updateTask;

    public DownloadState State
    {
        get;
        private set
        {
            field = value;

            if (value == DownloadState.Done)
                lastCompletionUTC = DateTime.UtcNow;

            NotifyStatusChanged();
        }
    } = DownloadState.Unknown;

    public Exception?                    EnsurementException { get; private set; }
    public FileInfo?                     RunnerOverride      { get; set; }
    public DirectoryInfo?                AssetDirectory      { get; private set; }
    public DirectoryInfo?                CEFRuntimeDirectory { get; private set; }
    public string                        LoadingDetail       { get; private set; } = string.Empty;
    public long?                         LoadingTotal        { get; private set; }
    public long                          LoadingDownloaded   { get; private set; }
    public double?                       LoadingProgress     { get; private set; }
    public IDalamudProgressSink?         ProgressSink        { get; set; }
    public event Action<DalamudUpdater>? StatusChanged;
    public static string                 OnlineHash { get; private set; } = string.Empty;
    public static string                 Version    { get; private set; } = string.Empty;

    public FileInfo? Runner
    {
        get => RunnerOverride ?? field;
        private set;
    }

    private static readonly ConcurrentDictionary<string, (long Length, long LastWriteTimeUTCTicks, string Hash)> CachedFileHashes =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly DirectoryInfo addonDirectory;
    private readonly DirectoryInfo cefRuntimeDirectory;
    private readonly DirectoryInfo assetDirectory;
    private readonly string        resourcesPath;

    private readonly HttpClient httpClient;

    private string releaseBaseURL = Links.DALAMUD_DISTRIBUTE_R2_BASE_URL;

    public DalamudUpdater
    (
        DirectoryInfo addonDirectory,
        DirectoryInfo runtimeDirectory,
        DirectoryInfo cefRuntimeDirectory,
        DirectoryInfo assetDirectory,
        string        resourcesPath,
        HttpClient?   httpClient = null
    )
    {
        this.addonDirectory      = addonDirectory;
        Runtime                  = runtimeDirectory;
        this.cefRuntimeDirectory = cefRuntimeDirectory;
        this.assetDirectory      = assetDirectory;
        this.resourcesPath       = resourcesPath;
        this.httpClient          = httpClient ?? XLHTTPClientFactory.Create(TimeSpan.FromSeconds(10), 50, DecompressionMethods.All);

        if (httpClient == null)
        {
            this.httpClient.Timeout = TimeSpan.FromSeconds(15);
            this.httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("XIVLauncherCN");
        }
    }

    public void Run() =>
        Run(false);

    public void Run
    (
        bool refreshVersionInfo
    )
    {
        if (State == DownloadState.Done && !refreshVersionInfo)
        {
            if (lastCompletionUTC is { } lastCompletion && DateTime.UtcNow - lastCompletion < TimeSpan.FromHours(24))
            {
                Log.Information("[DUPDATE] Dalamud 更新已完成，跳过重复检查");
                return;
            }

            Log.Information("[DUPDATE] Dalamud 上次更新已超过 24 小时，将重新检查");
        }

        var completion  = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var currentTask = Volatile.Read(ref updateTask);

        if (currentTask is { IsCompleted: false } || Interlocked.CompareExchange(ref updateTask, completion.Task, currentTask) != currentTask)
        {
            Log.Information("[DUPDATE] Dalamud 更新器已在运行, 复用当前任务");
            return;
        }

        Log.Information("[DUPDATE] 启动 Dalamud 更新器中...");
        EnsurementException = null;
        LoadingDetail       = string.Empty;
        LoadingTotal        = null;
        LoadingDownloaded   = 0;
        LoadingProgress     = null;
        State               = DownloadState.Unknown;

        Task.Run
        (async () =>
            {
                try
                {
                    const int MAX_TRIES = 3;

                    var isUpdated = false;

                    for (var tries = 0; tries < MAX_TRIES; tries++)
                    {
                        try
                        {
                            await UpdateDalamud(refreshVersionInfo).ConfigureAwait(false);
                            isUpdated = true;
                            break;
                        }
                        catch (Exception ex)
                        {
                            Log.Error(ex, "[DUPDATE] 更新失败, 重试 {TryCnt}/{MaxTries}...", tries + 1, MAX_TRIES);
                            EnsurementException = ex;

                            if (tries + 1 < MAX_TRIES)
                                await Task.Delay(TimeSpan.FromSeconds(tries + 1)).ConfigureAwait(false);
                        }
                    }

                    State = isUpdated ?
                                DownloadState.Done :
                                DownloadState.NoIntegrity;
                }
                finally
                {
                    completion.TrySetResult();
                }
            }
        );
    }

    public Task WaitForCompletionAsync() =>
        Volatile.Read(ref updateTask) ?? Task.CompletedTask;

    #region Steps

    private async Task UpdateDalamud
    (
        bool refreshVersionInfo
    )
    {
        try
        {
            Log.Information("[DUPDATE] 开始 Dalamud 更新进程");

            await InitVersionInfoAsync(refreshVersionInfo);
            var paths                  = PreparePaths();
            var currentVersionVerified = await UpdateDalamudCoreAsync(paths.addonPath, paths.currentVersionPath);
            await UpdateRuntimeAsync();
            await UpdateCEFRuntimeAsync(paths.currentVersionPath);
            await UpdateAssetsAsync();

            if (!currentVersionVerified && !CheckDalamudIntegrity(paths.currentVersionPath))
                throw new DalamudIntegrityException("完整性验证最终失败");

            Runner = new FileInfo(Path.Combine(paths.currentVersionPath.FullName, "Dalamud.Injector.exe"));
            SetLoadingDetail("正在启动...");
            ReportLoadingProgressCore(null, 0, null);

            Log.Information("[DUPDATE] Dalamud {Version} ({OnlineHash}) 准备完毕", Version, OnlineHash);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[DUPDATE] 更新 Dalamud 过程中发生错误");
            throw;
        }
    }

    private async Task InitVersionInfoAsync
    (
        bool refreshVersionInfo
    )
    {
        Log.Verbose("[DUPDATE] 开始检查版本信息");

        if (!refreshVersionInfo && !string.IsNullOrWhiteSpace(OnlineHash) && !string.IsNullOrWhiteSpace(Version))
        {
            Log.Verbose("[DUPDATE] 版本信息已存在: {Version} ({Hash})", Version, OnlineHash);
            return;
        }

        Log.Information("[DUPDATE] 正在获取最新版本信息");
        await GetDalamudVersionInfoAsync();
        Log.Information("[DUPDATE] 获取到版本: {Version} ({Hash})", Version, OnlineHash);
    }

    private (DirectoryInfo addonPath, DirectoryInfo currentVersionPath) PreparePaths()
    {
        Log.Verbose("[DUPDATE] 开始准备路径信息");

        var addonPath          = new DirectoryInfo(Path.Combine(addonDirectory.FullName, "Hooks"));
        var currentVersionPath = new DirectoryInfo(Path.Combine(addonPath.FullName,      Version));

        Log.Verbose
        (
            "[DUPDATE] 路径信息: 版本路径={Path}",
            currentVersionPath.FullName
        );

        return (addonPath, currentVersionPath);
    }

    private async Task<bool> UpdateDalamudCoreAsync
    (
        DirectoryInfo addonPath,
        DirectoryInfo currentVersionPath
    )
    {
        Log.Information("[DUPDATE] 开始检查 Dalamud 本体完整性");

        if (currentVersionPath.Exists && CheckDalamudIntegrity(currentVersionPath))
        {
            Log.Information("[DUPDATE] Dalamud 本体完整性检查已通过，无需更新");
            return true;
        }

        Log.Information("[DUPDATE] Dalamud 本体完整性检查未通过, 开始更新");
        SetLoadingDetail("正在更新核心...");

        try
        {
            Log.Information("[DUPDATE] 开始下载 Dalamud 本体");
            await DownloadDalamud(currentVersionPath).ConfigureAwait(false);

            Log.Information("[DUPDATE] 清理旧版本 Dalamud 文件");
            CleanUpOld(addonPath, Version);

            Log.Information("[DUPDATE] Dalamud 本体更新完成");
            return false;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[DUPDATE] 下载 Dalamud 本体失败");
            throw new DalamudIntegrityException("下载 Dalamud 失败", ex);
        }
    }

    private async Task UpdateRuntimeAsync() =>
        await DotNetRuntimeManager.EnsureRuntimeAsync
        (
            Runtime,
            RuntimeInfos.RUNTIME_VERSION,
            "win-x64",
            ".NET 运行时",
            SetLoadingDetail,
            ReportLoadingProgressCore
        ).ConfigureAwait(false);

    private async Task UpdateCEFRuntimeAsync
    (
        DirectoryInfo currentVersionPath
    )
    {
        var cefVersion = CEFRuntimeManager.ReadRequiredVersion(currentVersionPath);

        if (string.IsNullOrWhiteSpace(cefVersion))
        {
            CEFRuntimeDirectory = null;
            return;
        }

        CEFRuntimeDirectory = await CEFRuntimeManager.EnsureRuntimeAsync
                              (
                                  cefRuntimeDirectory,
                                  cefVersion,
                                  SetLoadingDetail,
                                  ReportLoadingProgressCore
                              ).ConfigureAwait(false);
    }

    private async Task UpdateAssetsAsync()
    {
        Log.Information("[DUPDATE] 开始验证资源文件完整性");

        SetLoadingDetail("正在更新资源文件...");
        ReportLoadingProgressCore(null, 0, null);

        try
        {
            var assetResult = await DalamudAssetManager.EnsureAssets(this, assetDirectory, httpClient).ConfigureAwait(false);
            AssetDirectory = assetResult.AssetDir;
            Log.Information("[DUPDATE] 资源文件验证完成: {Path}", AssetDirectory.FullName);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[DUPDATE] 资源文件验证失败");
            throw new DalamudIntegrityException("资源文件验证失败", ex);
        }
    }

    #endregion

    #region Dalamud

    private static void RefreshDalamudDevCache
    (
        DirectoryInfo addonPath,
        DirectoryInfo devPath
    )
    {
        try
        {
            PlatformHelpers.DeleteAndRecreateDirectory(devPath);
            PlatformHelpers.CopyFilesRecursively(addonPath, devPath);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[DUPDATE] 复制到 dev 目录失败");
        }
    }

    public static bool CheckDalamudIntegrity
    (
        DirectoryInfo addonPath
    )
    {
        try
        {
            var injector   = new FileInfo(Path.Combine(addonPath.FullName, "Dalamud.Injector.exe"));
            var dalamud    = new FileInfo(Path.Combine(addonPath.FullName, "Dalamud.dll"));
            var imGuiScene = new FileInfo(Path.Combine(addonPath.FullName, "ImGuiScene.dll"));

            if (!injector.Exists || !dalamud.Exists || !imGuiScene.Exists)
            {
                Log.Error("[DUPDATE] 缺少核心文件");
                return false;
            }

            if (!CanRead(injector) || !CanRead(dalamud) || !CanRead(imGuiScene))
            {
                Log.Error("[DUPDATE] 无法打开核心文件");
                return false;
            }

            var hashesPath = Path.Combine(addonPath.FullName, "hashes.json");

            if (!File.Exists(hashesPath))
            {
                Log.Error("[DUPDATE] 无 hashes.json");
                return false;
            }

            if (!string.IsNullOrEmpty(OnlineHash))
            {
                var hashHash = ComputeFileHash(hashesPath);

                if (OnlineHash != hashHash)
                {
                    Log.Error("[UPDATE] hashes.json 哈希比对不一致, 本地: {LocalHash}, 远程: {OnlineHash}", hashHash, OnlineHash);
                    return false;
                }
            }

            return CheckIntegrity(addonPath, File.ReadAllText(hashesPath));
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[DUPDATE] 无 Dalamud 完整性");
            return false;
        }
    }

    public async Task GetDalamudVersionInfoAsync()
    {
        releaseBaseURL = Links.DALAMUD_DISTRIBUTE_R2_BASE_URL;

        Log.Information
        (
            "[DUPDATE] 使用 Dalamud 发行源 {ReleaseBaseUrl}",
            releaseBaseURL
        );

        var releaseText = await httpClient.GetStringAsync(Links.DALAMUD_DISTRIBUTE_R2_VERSION_URL).ConfigureAwait(false);
        var version     = releaseText.Trim();

        if (string.IsNullOrWhiteSpace(version))
            throw new InvalidDataException($"[DUPDATE] 发行源返回空版本信息: {Links.DALAMUD_DISTRIBUTE_R2_VERSION_URL}");
        Version = version;
        Log.Information("[DUPDATE] 获取到发行版本: {Version}", Version);

        var hashesURL    = GetReleaseAssetURL("hashes.json");
        var downloadPath = PlatformHelpers.GetTempFileName();

        try
        {
            using (var fileResponse = await httpClient.GetAsync(hashesURL, HttpCompletionOption.ResponseHeadersRead))
            {
                await fileResponse.EnsureSuccessWithDiagnosticsAsync().ConfigureAwait(false);
                await using (var fileStream = new FileStream(downloadPath, FileMode.Create, FileAccess.Write, FileShare.None))
                    await fileResponse.Content.CopyToAsync(fileStream);
            }

            var hash = ComputeFileHash(downloadPath);

            Log.Information("[DUPDATE] 获取到远端 Dalamud 哈希: {Hash}", hash);
            OnlineHash = hash;
        }
        finally
        {
            if (File.Exists(downloadPath))
                File.Delete(downloadPath);
        }
    }

    private async Task DownloadDalamud
    (
        DirectoryInfo addonPath
    )
    {
        try
        {
            var devPath = new DirectoryInfo(Path.Combine(addonPath.FullName, "..", "dev"));

            if (!addonPath.Exists)
                addonPath.Create();

            var downloadURL = GetReleaseAssetURL("latest.7z");
            Log.Information("[DUPDATE] 下载完整包: {Url}", downloadURL);
            await DownloadDalamudPackage(addonPath, downloadURL).ConfigureAwait(false);

            CachedFileHashes.Clear();
            RefreshDalamudDevCache(addonPath, devPath);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[DUPDATE] 下载过程中发生错误");
            throw;
        }
    }

    #endregion

    #region Utility

    private string GetReleaseAssetURL
    (
        string fileName
    ) =>
        $"{releaseBaseURL}/{Version}/{fileName}";

    private async Task DownloadDalamudPackage
    (
        DirectoryInfo addonPath,
        string        downloadURL
    )
    {
        var downloadPath = PlatformHelpers.GetTempFileName();

        try
        {
            await DownloadFiles([(downloadURL, downloadPath)]).ConfigureAwait(false);
            if (addonPath.Exists)
                addonPath.Delete(true);
            addonPath.Create();
            PlatformHelpers.Unzip7ZAsset(downloadPath, addonPath.FullName, resourcesPath);
        }
        finally
        {
            if (File.Exists(downloadPath))
                File.Delete(downloadPath);
        }
    }

    private static bool CheckIntegrity
    (
        DirectoryInfo directory,
        string        hashesJSON
    )
    {
        try
        {
            Log.Verbose("[DUPDATE] 开始检查目录 {Directory} 的完整性", directory.FullName);

            var hashes = JsonSerializer.Deserialize<Dictionary<string, string>>(hashesJSON);
            if (hashes == null)
                throw new InvalidDataException("Dalamud 文件校验清单为空");

            foreach (var hash in hashes)
            {
                var file   = Path.Combine(directory.FullName, hash.Key.Replace("\\", "/"));
                var hashed = ComputeFileHash(file);

                if (hashed != hash.Value)
                {
                    Log.Error("[DUPDATE] 完整性检查失败: {File} ({ExpectedHash} - {ActualHash})", file, hash.Value, hashed);
                    return false;
                }
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[DUPDATE] 完整性检查失败");
            return false;
        }

        return true;
    }

    private static bool CanRead
    (
        FileInfo info
    )
    {
        try
        {
            using var stream = info.OpenRead();
            stream.ReadByte();
        }
        catch
        {
            return false;
        }

        return true;
    }

    private static string ComputeFileHash
    (
        string path
    )
    {
        try
        {
            var fileInfo = new FileInfo(path);
            fileInfo.Refresh();

            var fileLength            = fileInfo.Length;
            var lastWriteTimeUTCTicks = fileInfo.LastWriteTimeUtc.Ticks;

            if (CachedFileHashes.TryGetValue
                    (path, out var cachedFileHash)                 &&
                cachedFileHash.Length                == fileLength &&
                cachedFileHash.LastWriteTimeUTCTicks == lastWriteTimeUTCTicks)
                return cachedFileHash.Hash;

            using var stream = fileInfo.Open
            (
                new FileStreamOptions
                {
                    Access     = FileAccess.Read,
                    BufferSize = 128 * 1024,
                    Mode       = FileMode.Open,
                    Options    = FileOptions.SequentialScan,
                    Share      = FileShare.ReadWrite | FileShare.Delete
                }
            );
            using var md5 = MD5.Create();

            var hash = Convert.ToHexString(md5.ComputeHash(stream));
            CachedFileHashes[path] = (fileLength, lastWriteTimeUTCTicks, hash);
            return hash;
        }
        catch (Exception e)
        {
            throw new Exception("Error computing file hash: " + e.Message);
        }
    }

    private static void CleanUpOld
    (
        DirectoryInfo addonPath,
        string        currentVer
    )
    {
        if (!addonPath.Exists)
            return;

        foreach (var directory in addonPath.GetDirectories())
        {
            if (directory.Name == "dev" || directory.Name == currentVer) continue;

            try
            {
                directory.Delete(true);
            }
            catch
            {
                // ignored
            }
        }
    }

    public async Task DownloadFile
    (
        string url,
        string path
    ) =>
        await DownloadFiles([(url, path)]).ConfigureAwait(false);

    internal async Task DownloadFiles
    (
        IReadOnlyList<(string Url, string Path)> files
    )
    {
        using var downloader = new HTTPClientDownloadWithProgress(files);
        downloader.ProgressChanged += ReportLoadingProgressCore;

        await downloader.Download().ConfigureAwait(false);
    }

    #endregion

    #region UI

    private void SetLoadingDetail
    (
        string message
    )
    {
        LoadingDetail = message;
        ProgressSink?.SetLoadingMessage(message);
        NotifyStatusChanged();
    }

    public void ShowLoading() =>
        ProgressSink?.ShowLoading();

    public void HideLoading() =>
        ProgressSink?.HideLoading();

    private void ReportLoadingProgressCore
    (
        long?   size,
        long    downloaded,
        double? progress
    )
    {
        LoadingTotal      = size;
        LoadingDownloaded = downloaded;
        LoadingProgress   = progress;
        ProgressSink?.ReportLoadingProgress(size, downloaded, progress);
        NotifyStatusChanged();
    }

    private void NotifyStatusChanged() =>
        StatusChanged?.Invoke(this);

    #endregion

    public enum DownloadState
    {
        Unknown,
        Done,
        NoIntegrity // fail with error message
    }
}
