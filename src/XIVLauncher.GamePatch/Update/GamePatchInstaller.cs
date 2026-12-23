using System.Buffers;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml.Linq;
using Serilog;
using XIVLauncher.Core.Constants;
using XIVLauncher.GamePatch.Integrity.Models;
using XIVLauncher.GamePatch.Models;
using XIVLauncher.GamePatch.Update.Models;

namespace XIVLauncher.GamePatch.Update;

public sealed class GamePatchInstaller : IDisposable
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        NumberHandling              = JsonNumberHandling.AllowReadingFromString,
        PropertyNameCaseInsensitive = true
    };

    private readonly HttpClient client = new()
    {
        DefaultRequestVersion = HttpVersion.Version20,
        DefaultVersionPolicy  = HttpVersionPolicy.RequestVersionOrLower
    };

    public GamePatchInstaller() =>
        client.DefaultRequestHeaders.UserAgent.ParseAdd(USER_AGENT);

    public void Dispose() =>
        client.Dispose();

    public async Task InstallAsync
    (
        GameUpdatePlan                plan,
        DirectoryInfo                 gamePath,
        DirectoryInfo                 patchPath,
        VCDIFFClient                  vcdiffClient,
        bool                          keepPatches,
        TimeSpan                      progressUpdateInterval,
        IProgress<GamePatchProgress>? progress,
        CancellationToken             cancellationToken
    )
    {
        var packageRoot = Path.Combine(patchPath.FullName, "v3");
        Directory.CreateDirectory(packageRoot);

        Log.Information
        (
            "[V3Patch] 开始安装更新, 游戏 {GamePath}, 补丁 {PatchPath}, 包数量 {PackageCount}, 保留补丁 {KeepPatches}",
            gamePath.FullName,
            patchPath.FullName,
            plan.Packages.Count,
            keepPatches
        );

        var sourceFiles   = new Dictionary<string, SourceFileInfo>(StringComparer.OrdinalIgnoreCase);
        var sourceBaseURL = string.Empty;
        var sourceVersion = string.Empty;

        Log.Information("[V3Patch] 正在获取完整性清单 {Url}", SdoInfos.CLIENT_ALL_FILES_LIST_URL);

        try
        {
            var sourceFilesText = await client.GetStringAsync(SdoInfos.CLIENT_ALL_FILES_LIST_URL, cancellationToken).ConfigureAwait(false);
            var sourceFileLines = sourceFilesText.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);

            if (sourceFileLines.Length > 0)
            {
                var headerParts = sourceFileLines[0].Split('|');
                if (headerParts.Length >= 1)
                    sourceBaseURL = headerParts[0];

                if (headerParts.Length >= 3)
                    sourceVersion = headerParts[2];
            }

            foreach (var line in sourceFileLines.Skip(1))
            {
                var lineParts = line.Split('|');
                if (lineParts.Length < 3)
                    continue;

                if (!GamePathNormalizer.TryNormalizeGameRelativePath(lineParts[0], out var gameRelativePath) ||
                    !long.TryParse(lineParts[1], out var fileSize)                                           ||
                    fileSize < 0)
                    continue;

                sourceFiles[gameRelativePath] = new(fileSize, lineParts[2], GamePathNormalizer.NormalizeDownloadPath(lineParts[0]));
            }

            Log.Information("[V3Patch] 完整性清单解析完成, 版本 {SourceVersion}, 文件数 {FileCount}", sourceVersion, sourceFiles.Count);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested && ex is HttpRequestException or IOException or TaskCanceledException)
        {
            Log.Warning(ex, "[V3Patch] 获取完整性清单失败, 将回退使用补丁包内置校验信息");
        }

        var reachedTargetFiles = new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);
        var state              = new PackageApplyState();

        for (var packageIndex = 0; packageIndex < plan.Packages.Count; packageIndex++)
        {
            var package    = plan.Packages[packageIndex];
            var isFinalHop = string.Equals(sourceVersion, package.To, StringComparison.Ordinal);
            var packageName = string.IsNullOrWhiteSpace(package.Name) ?
                                  $"{package.From}-{package.To}" :
                                  package.Name;

            foreach (var invalidChar in Path.GetInvalidFileNameChars())
                packageName = packageName.Replace(invalidChar, '_');

            var packageDirectory = Path.Combine(packageRoot, packageName);
            Directory.CreateDirectory(packageDirectory);

            var packagePhaseSuffix = plan.Packages.Count > 1 ?
                                         $"（更新包 {packageIndex + 1}/{plan.Packages.Count}）" :
                                         string.Empty;

            Log.Information
            (
                "[V3Patch] 开始处理更新包 {PackageIndex}/{PackageCount}, 名称 {PackageName}, 版本 {FromVersion} -> {ToVersion}, 清单 {FileListURL}",
                packageIndex + 1,
                plan.Packages.Count,
                packageName,
                package.From,
                package.To,
                package.FileListURL
            );

            progress?.Report
            (
                new()
                {
                    PhaseText   = $"正在获取更新清单{packagePhaseSuffix}",
                    CurrentFile = package.FileListURL
                }
            );

            var fileListURLs = BuildDownloadUrls(package.FileListURL, plan.BaseURL, plan.BackupBaseURL);
            var fileListJSON = await DownloadStringAsync(fileListURLs, cancellationToken).ConfigureAwait(false);
            var fileList     = JsonSerializer.Deserialize<GamePackageFileList>(fileListJSON, SerializerOptions) ?? throw new InvalidDataException("未能解析 V3 更新清单");

            if (fileList.FileList.Count == 0)
                throw new InvalidDataException("V3 更新清单为空");

            var  packageFiles  = BuildPackageFilePaths(packageDirectory, fileList.FileList);
            long totalDownload = 0;

            foreach (var entry in fileList.FileList)
            {
                if (entry.Size < 0 || long.MaxValue - totalDownload < entry.Size)
                    throw new InvalidDataException($"V3 更新包文件大小无效: {entry.Path}");

                totalDownload += entry.Size;
            }

            Log.Information("[V3Patch] 更新包清单解析完成, 文件数 {FileCount}, 下载大小 {TotalDownload}", fileList.FileList.Count, totalDownload);

            state.BeginPackage(progressUpdateInterval);

            await Parallel.ForAsync
            (
                0,
                fileList.FileList.Count,
                new ParallelOptions
                {
                    MaxDegreeOfParallelism = Math.Min(Math.Max(Environment.ProcessorCount, 1), MAX_PACKAGE_DOWNLOAD_CONCURRENCY),
                    CancellationToken      = cancellationToken
                },
                async (entryIndex, token) =>
                {
                    var entry         = fileList.FileList[entryIndex];
                    var localFilePath = packageFiles[entryIndex];
                    var fileName      = Path.GetFileName(localFilePath);

                    if (File.Exists(localFilePath))
                    {
                        var fileInfo = new FileInfo(localFilePath);

                        if (fileInfo.Length == entry.Size && await IsFileValidAsync(localFilePath, entry.Md5, token).ConfigureAwait(false))
                        {
                            Log.Information("[V3Patch] 更新包文件已存在且校验通过 {FileName}, 大小 {Size}", fileName, entry.Size);
                            Interlocked.Add(ref state.Downloaded, entry.Size);
                            Interlocked.Increment(ref state.ReusedPackageFileCount);
                            ReportDownloadProgress(fileName, 0, true);
                            return;
                        }
                    }

                    var primaryDownloadBaseURL = string.IsNullOrWhiteSpace(fileList.BaseURL) ?
                                                     plan.BaseURL :
                                                     fileList.BaseURL;
                    var backupDownloadBaseURL = string.IsNullOrWhiteSpace(fileList.BackupBaseURL) ?
                                                    plan.BackupBaseURL :
                                                    fileList.BackupBaseURL;
                    var downloadUrls = BuildDownloadUrls
                    (
                        entry.URL,
                        primaryDownloadBaseURL,
                        backupDownloadBaseURL,
                        plan.BaseURL,
                        plan.BackupBaseURL
                    );

                    await DownloadFileAsync
                        (
                            downloadUrls,
                            localFilePath,
                            entry.Md5,
                            entry.Size,
                            byteDelta => ReportDownloadProgress(fileName, byteDelta, false),
                            token
                        )
                        .ConfigureAwait(false);

                    ReportDownloadProgress(fileName, 0, true);
                }
            ).ConfigureAwait(false);

            PatchManifest? manifest       = null;
            var            archiveEntries = new Dictionary<string, ArchiveEntrySource>(StringComparer.OrdinalIgnoreCase);

            for (var packageFileIndex = 0; packageFileIndex < packageFiles.Length; packageFileIndex++)
            {
                await using var archive = await ZipFile.OpenReadAsync(packageFiles[packageFileIndex], cancellationToken).ConfigureAwait(false);

                if (manifest == null)
                {
                    var mapEntry = archive.GetEntry("patch_delta_direct.dat");

                    if (mapEntry != null)
                    {
                        await using var stream   = await mapEntry.OpenAsync(cancellationToken).ConfigureAwait(false);
                        var             document = await XDocument.LoadAsync(stream, LoadOptions.None, cancellationToken).ConfigureAwait(false);
                        manifest = ParsePatchManifest(document);
                    }
                }

                foreach (var entry in archive.Entries)
                {
                    if (string.IsNullOrEmpty(entry.Name))
                        continue;

                    archiveEntries.TryAdd(entry.FullName.Replace('\\', '/'), new(packageFileIndex, entry.FullName));
                }
            }

            if (manifest == null)
                throw new InvalidDataException("更新包缺少 patch_delta_direct.dat");

            var emptyItems   = ResolveGameArchiveItems(manifest.EmptyItems, archiveEntries, "空文件");
            var deleteItems  = ResolveGameDeleteItems(manifest.DeleteItems);
            var newItems     = ResolveGameArchiveItems(manifest.NewItems,   archiveEntries, "新增文件");
            var deltaItems   = ResolveGameArchiveItems(manifest.DeltaItems, archiveEntries, "差分文件");
            var resultMd5Map = manifest.ResultMd5Map;

            var applyTotal          = emptyItems.Count + deleteItems.Count + newItems.Count + deltaItems.Count;
            var verifyExistingFiles = state.ReusedPackageFileCount > 0;

            Log.Information
            (
                "[V3Patch] 更新包索引解析完成, 空文件 {EmptyCount}, 删除 {DeleteCount}, 新增 {NewCount}, 差分 {DeltaCount}, 压缩包数 {ArchiveCount}",
                emptyItems.Count,
                deleteItems.Count,
                newItems.Count,
                deltaItems.Count,
                packageFiles.Length
            );
            Log.Information("[V3Patch] 目标文件预检 {PrecheckTargetFiles}, 包 {PackageName}", verifyExistingFiles, packageName);

            foreach (var item in emptyItems)
                await ExtractPackageFileAsync(item, true, cancellationToken).ConfigureAwait(false);

            foreach (var item in deleteItems)
                DeleteRemovedFile(item);

            var regularNewItems = new List<ResolvedArchiveItem>(newItems.Count);
            var versionNewItems = new List<ResolvedArchiveItem>();

            foreach (var item in newItems)
            {
                if (item.GameRelativePath.EndsWith(".ver", StringComparison.OrdinalIgnoreCase))
                    versionNewItems.Add(item);
                else
                    regularNewItems.Add(item);
            }

            foreach (var item in regularNewItems)
                await ExtractPackageFileAsync(item, false, cancellationToken).ConfigureAwait(false);

            var regularDeltaItems = new List<ResolvedArchiveItem>(deltaItems.Count);
            var versionDeltaItems = new List<ResolvedArchiveItem>();

            foreach (var item in deltaItems)
            {
                if (item.GameRelativePath.EndsWith(".ver", StringComparison.OrdinalIgnoreCase))
                    versionDeltaItems.Add(item);
                else
                    regularDeltaItems.Add(item);
            }

            await Parallel.ForAsync
            (
                0,
                regularDeltaItems.Count,
                new ParallelOptions
                {
                    MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 1, MAX_CONCURRENT_MERGES),
                    CancellationToken      = cancellationToken
                },
                async (index, token) => await ApplyOneAsync(regularDeltaItems[index], token).ConfigureAwait(false)
            ).ConfigureAwait(false);

            foreach (var item in versionNewItems)
                await ExtractPackageFileAsync(item, false, cancellationToken).ConfigureAwait(false);

            foreach (var item in versionDeltaItems)
                await ApplyOneAsync(item, cancellationToken).ConfigureAwait(false);

            if (!keepPatches)
            {
                Log.Information("[V3Patch] 删除更新包缓存 {PackageDirectory}", packageDirectory);
                Directory.Delete(packageDirectory, true);
            }

            Log.Information("[V3Patch] 更新包处理完成 {PackageName}", packageName);

            continue;

            void ReportApplyProgress
            (
                string phaseText,
                string currentFile,
                double fileFraction,
                bool   force = false
            )
            {
                var ticks    = Stopwatch.GetTimestamp();
                var previous = Interlocked.Read(ref state.LastApplyReportTicks);

                if (!force &&
                    (ticks - previous < state.ReportIntervalTicks || Interlocked.CompareExchange(ref state.LastApplyReportTicks, ticks, previous) != previous))
                    return;

                var currentApplied = Interlocked.Read(ref state.Applied);
                progress?.Report
                (
                    new()
                    {
                        PhaseText      = phaseText,
                        CurrentFile    = currentFile,
                        Progress       = currentApplied + fileFraction,
                        Total          = applyTotal,
                        StatusText     = $"{currentApplied}/{applyTotal}",
                        IsByteProgress = false
                    }
                );
            }

            void DeleteRemovedFile
            (
                ResolvedDeleteItem item
            )
            {
                var targetPath = GamePathNormalizer.CombineWithRootPath(gamePath.FullName, item.GameRelativePath);

                if (File.Exists(targetPath))
                {
                    ClearReadOnlyAttribute(targetPath);
                    File.Delete(targetPath);
                    Log.Information("[V3Patch] 已删除废弃文件 {Path}", item.TargetRelativePath);
                }

                var completed = Interlocked.Increment(ref state.Applied);
                ReportApplyProgress($"正在安装更新文件{packagePhaseSuffix}", item.TargetRelativePath, 0, true);
                Log.Debug("[V3Patch] 删除步骤完成 {Path}, 进度 {Applied}/{Total}", item.TargetRelativePath, completed, applyTotal);
            }

            async Task ExtractPackageFileAsync
            (
                ResolvedArchiveItem item,
                bool                isEmptyFile,
                CancellationToken   token
            )
            {
                var targetPath = GamePathNormalizer.CombineWithRootPath(gamePath.FullName, item.GameRelativePath);

                if (reachedTargetFiles.ContainsKey(item.GameRelativePath))
                {
                    var skipped = Interlocked.Increment(ref state.Applied);
                    Log.Information("[V3Patch] 文件已回退至目标版本, 跳过后续写入 {Path}, 进度 {Applied}/{Total}", item.TargetRelativePath, skipped, applyTotal);
                    ReportApplyProgress($"正在安装更新文件{packagePhaseSuffix}", item.TargetRelativePath, 0, true);
                    return;
                }

                var expectedMd5 = ResolveExpectedMd5(item.GameRelativePath, isFinalHop, sourceFiles, resultMd5Map, plan.TargetGameVersion);
                var directory   = Path.GetDirectoryName(targetPath);

                if (!string.IsNullOrEmpty(directory))
                    Directory.CreateDirectory(directory);

                ReportApplyProgress($"正在安装更新文件{packagePhaseSuffix}", item.TargetRelativePath, 0, true);

                var tempPath = string.Concat(targetPath, TEMP_EXTENSION);

                try
                {
                    if (isEmptyFile && item.Source == null)
                    {
                        await File.WriteAllBytesAsync(tempPath, [], token).ConfigureAwait(false);
                    }
                    else
                    {
                        var source      = item.Source ?? throw new FileNotFoundException($"更新包缺少文件: {item.TargetRelativePath}");
                        var archivePath = packageFiles[source.PackageFileIndex];

                        await using var archive = await ZipFile.OpenReadAsync(archivePath, token).ConfigureAwait(false);
                        var entry = archive.GetEntry(source.EntryName) ?? throw new FileNotFoundException($"更新包缺少文件: {source.EntryName}", source.EntryName);
                        await using var entryStream = await entry.OpenAsync(token).ConfigureAwait(false);
                        await using var target = new FileStream
                        (
                            tempPath,
                            new FileStreamOptions
                            {
                                Mode       = FileMode.Create,
                                Access     = FileAccess.Write,
                                Share      = FileShare.None,
                                BufferSize = FILE_STREAM_BUFFER_SIZE,
                                Options    = FileOptions.Asynchronous | FileOptions.SequentialScan
                            }
                        );
                        using var hash   = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
                        var       buffer = ArrayPool<byte>.Shared.Rent(FILE_STREAM_BUFFER_SIZE);

                        try
                        {
                            while (true)
                            {
                                var read = await entryStream.ReadAsync(buffer.AsMemory(0, FILE_STREAM_BUFFER_SIZE), token).ConfigureAwait(false);
                                if (read == 0)
                                    break;

                                await target.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                                hash.AppendData(buffer.AsSpan(0, read));
                                Interlocked.Add(ref state.TotalWrittenBytes, read);
                            }

                            await target.FlushAsync(token).ConfigureAwait(false);
                        }
                        finally
                        {
                            ArrayPool<byte>.Shared.Return(buffer);
                        }

                        if (!string.IsNullOrWhiteSpace(expectedMd5))
                        {
                            var actualMd5 = Convert.ToHexString(hash.GetHashAndReset());
                            if (!string.Equals(actualMd5, expectedMd5, StringComparison.OrdinalIgnoreCase))
                                throw new InvalidDataException($"V3 新增文件校验失败: {item.TargetRelativePath}");
                        }
                    }

                    ClearReadOnlyAttribute(targetPath);
                    File.Move(tempPath, targetPath, true);
                    Interlocked.Increment(ref state.RebuildFileCount);
                }
                catch
                {
                    TryDeleteFile(tempPath);
                    throw;
                }

                var completed = Interlocked.Increment(ref state.Applied);
                Log.Information("[V3Patch] 更新文件写入完成 {Path}, 进度 {Applied}/{Total}", item.TargetRelativePath, completed, applyTotal);
                ReportApplyProgress($"正在安装更新文件{packagePhaseSuffix}", item.TargetRelativePath, 0, true);
            }

            async Task ApplyOneAsync
            (
                ResolvedArchiveItem item,
                CancellationToken   token
            )
            {
                var targetRelativePath = item.TargetRelativePath;
                var gameRelativePath   = item.GameRelativePath;
                var (packageFileIndex, entryName) = item.Source ?? throw new FileNotFoundException($"更新包缺少差分文件: {targetRelativePath}");
                var archivePath = packageFiles[packageFileIndex];
                var targetPath  = GamePathNormalizer.CombineWithRootPath(gamePath.FullName, gameRelativePath);
                var fileExists  = File.Exists(targetPath);

                if (reachedTargetFiles.ContainsKey(gameRelativePath))
                {
                    var skipped = Interlocked.Increment(ref state.Applied);
                    Log.Information("[V3Patch] 文件已回退至目标版本, 跳过后续差分 {Path}, 进度 {Applied}/{Total}", targetRelativePath, skipped, applyTotal);
                    ReportApplyProgress($"正在安装更新文件{packagePhaseSuffix}", targetRelativePath, 0, true);
                    return;
                }

                var expectedTargetMd5  = string.Empty;
                var expectedTargetSize = -1L;
                var targetDownloadPath = GamePathNormalizer.ToCanonicalSdoPathFromGameRelativePath(gameRelativePath);
                var hasTargetFile      = sourceFiles.TryGetValue(gameRelativePath, out var targetFile);

                if (hasTargetFile && targetFile != null)
                {
                    expectedTargetMd5  = targetFile.Md5;
                    expectedTargetSize = targetFile.Size;
                    targetDownloadPath = targetFile.DownloadPath;
                }
                else if (string.Equals
                             (gameRelativePath, "game/ffxivgame.ver", StringComparison.OrdinalIgnoreCase) &&
                         !string.IsNullOrWhiteSpace(plan.TargetGameVersion))
                {
                    var targetVersionBytes = Encoding.ASCII.GetBytes(plan.TargetGameVersion);
                    expectedTargetMd5  = Convert.ToHexString(MD5.HashData(targetVersionBytes));
                    expectedTargetSize = targetVersionBytes.Length;
                }

                if (resultMd5Map.TryGetValue(gameRelativePath, out var hopMd5) && !string.IsNullOrWhiteSpace(hopMd5))
                {
                    if (!isFinalHop || string.IsNullOrWhiteSpace(expectedTargetMd5))
                        expectedTargetMd5 = hopMd5;
                }

                var isVersionFile    = gameRelativePath.EndsWith(".ver", StringComparison.OrdinalIgnoreCase);
                var isSmallFile      = expectedTargetSize is >= 0 and < SMALL_FILE_MD5_THRESHOLD;
                var isSmallOrVersion = isSmallFile || isVersionFile;
                var isLargeFile      = expectedTargetSize >= LARGE_FILE_THRESHOLD;
                var allowInPlace     = !isSmallOrVersion && fileExists;
                var computeMd5       = isSmallOrVersion  && !string.IsNullOrWhiteSpace(expectedTargetMd5);

                if (verifyExistingFiles && fileExists && isSmallOrVersion && !string.IsNullOrWhiteSpace(expectedTargetMd5))
                {
                    var precheckStartTicks = Stopwatch.GetTimestamp();
                    var targetInfo         = new FileInfo(targetPath);
                    var isTargetVersion = (expectedTargetSize < 0 || targetInfo.Length == expectedTargetSize) &&
                                          await IsFileValidAsync(targetPath, expectedTargetMd5, token).ConfigureAwait(false);
                    Interlocked.Add(ref state.PrecheckTicks, Stopwatch.GetTimestamp() - precheckStartTicks);

                    if (isTargetVersion)
                    {
                        var skipped = Interlocked.Increment(ref state.Applied);

                        if (isFinalHop)
                            reachedTargetFiles.TryAdd(gameRelativePath, 0);

                        Log.Information("[V3Patch] 更新文件已是目标版本, 跳过 {Path}, 进度 {Applied}/{Total}", targetRelativePath, skipped, applyTotal);
                        ReportApplyProgress($"正在安装更新文件{packagePhaseSuffix}", targetRelativePath, 0, true);
                        return;
                    }
                }

                ReportApplyProgress($"正在安装更新文件{packagePhaseSuffix}", targetRelativePath, 0, true);

                var fileProgress = new InlineProgress<double>
                    (fraction => ReportApplyProgress($"正在安装更新文件{packagePhaseSuffix}", targetRelativePath, fraction));

                var gateHeld = false;

                if (isLargeFile)
                {
                    await state.LargeFileGate.WaitAsync(token).ConfigureAwait(false);
                    gateHeld = true;
                }

                try
                {
                    var               mergeStartTicks = Stopwatch.GetTimestamp();
                    VCDIFFApplyResult applyResult;

                    try
                    {
                        applyResult = await vcdiffClient.ApplyVCDIFFAsync
                                                        (
                                                            fileExists ?
                                                                targetPath :
                                                                string.Empty,
                                                            targetPath,
                                                            archivePath,
                                                            entryName,
                                                            isFinalHop ?
                                                                expectedTargetSize :
                                                                -1L,
                                                            allowInPlace,
                                                            computeMd5,
                                                            fileProgress,
                                                            token
                                                        )
                                                        .ConfigureAwait(false);

                        if (computeMd5 && !DigestMatches(applyResult, expectedTargetMd5))
                            throw new InvalidDataException($"V3 差分产物校验失败: {targetRelativePath}");
                    }
                    catch (Exception ex) when
                        (!token.IsCancellationRequested &&
                         ex is IOException or InvalidDataException or TimeoutException or InvalidOperationException or Win32Exception
                             or UnauthorizedAccessException)
                    {
                        Interlocked.Add(ref state.MergeTicks, Stopwatch.GetTimestamp() - mergeStartTicks);

                        var finalExpectedMd5 = hasTargetFile && targetFile != null ?
                                                   targetFile.Md5 :
                                                   expectedTargetMd5;

                        if (!string.IsNullOrWhiteSpace(finalExpectedMd5) &&
                            File.Exists(targetPath)                      &&
                            await IsFileValidAsync(targetPath, finalExpectedMd5, token).ConfigureAwait(false))
                        {
                            var skipped = Interlocked.Increment(ref state.Applied);

                            if (hasTargetFile)
                                reachedTargetFiles.TryAdd(gameRelativePath, 0);

                            Log.Information("[V3Patch] 更新文件已是目标版本, 跳过 {Path}, 进度 {Applied}/{Total}", targetRelativePath, skipped, applyTotal);
                            ReportApplyProgress($"正在安装更新文件{packagePhaseSuffix}", targetRelativePath, 0, true);
                            return;
                        }

                        Log.Warning(ex, "[V3Patch] 差分合并失败, 回退下载目标版本完整文件 {Path}", targetRelativePath);

                        if (string.IsNullOrWhiteSpace(sourceBaseURL) || !hasTargetFile || targetFile == null)
                        {
                            Log.Error("[V3Patch] 目标清单缺少文件或缺少下载地址, 无法回退 {Path}", targetRelativePath);
                            throw;
                        }

                        ReportApplyProgress($"正在修复更新文件{packagePhaseSuffix}", targetRelativePath, 0, true);

                        using var fallbackDownloader = new GameFileDownloader();
                        fallbackDownloader.ProgressReportInterval = Math.Max(1, (int)progressUpdateInterval.TotalMilliseconds);
                        fallbackDownloader.Construct
                        (
                            [
                                new IntegrityPathEntry
                                (
                                    0,
                                    targetDownloadPath,
                                    GamePathNormalizer.ToCanonicalSdoPathFromGameRelativePath(gameRelativePath),
                                    gameRelativePath,
                                    gameRelativePath["game/".Length..],
                                    targetFile.Md5,
                                    (ulong)targetFile.Size
                                )
                            ],
                            sourceBaseURL,
                            sourceVersion
                        );

                        await fallbackDownloader.VerifyFiles(gamePath.FullName, false, 1, token).ConfigureAwait(false);

                        if (fallbackDownloader.GetBrokenFiles().Count > 0)
                        {
                            fallbackDownloader.QueueInstall(0, targetDownloadPath);
                            await fallbackDownloader.Install(gamePath.FullName, 1, token).ConfigureAwait(false);
                        }

                        var repairedInfo = new FileInfo(targetPath);
                        if (repairedInfo.Length != targetFile.Size ||
                            !await IsFileValidAsync(targetPath, targetFile.Md5, token).ConfigureAwait(false))
                            throw new InvalidDataException($"完整目标文件回退校验失败: {targetRelativePath}", ex);

                        Interlocked.Increment(ref state.RebuildFileCount);
                        reachedTargetFiles.TryAdd(gameRelativePath, 0);
                        var repaired = Interlocked.Increment(ref state.Applied);
                        Log.Information("[V3Patch] 完整目标文件回退完成 {Path}, 进度 {Applied}/{Total}", targetRelativePath, repaired, applyTotal);
                        ReportApplyProgress($"正在安装更新文件{packagePhaseSuffix}", targetRelativePath, 0, true);
                        return;
                    }

                    Interlocked.Add(ref state.MergeTicks, Stopwatch.GetTimestamp() - mergeStartTicks);

                    if (applyResult.UsedInPlace)
                    {
                        Interlocked.Increment(ref state.InPlaceFileCount);
                        Interlocked.Add(ref state.TotalSkippedBytes, applyResult.SkippedBytes);
                    }
                    else
                    {
                        Interlocked.Increment(ref state.RebuildFileCount);
                    }

                    Interlocked.Add(ref state.TotalWrittenBytes, applyResult.WrittenBytes);

                    var completed = Interlocked.Increment(ref state.Applied);
                    Log.Information
                    (
                        "[V3Patch] 更新文件安装完成 {Path}, 原位 {InPlace}, 跳过 {SkippedBytes}, 写入 {WrittenBytes}, 进度 {Applied}/{Total}",
                        targetRelativePath,
                        applyResult.UsedInPlace,
                        applyResult.SkippedBytes,
                        applyResult.WrittenBytes,
                        completed,
                        applyTotal
                    );
                    ReportApplyProgress($"正在安装更新文件{packagePhaseSuffix}", targetRelativePath, 0, true);
                }
                finally
                {
                    if (gateHeld)
                        state.LargeFileGate.Release();
                }
            }


            void ReportDownloadProgress
            (
                string fileName,
                long   byteDelta,
                bool   force
            )
            {
                var current = Interlocked.Add(ref state.Downloaded, byteDelta);
                if (byteDelta != 0)
                    Interlocked.Add(ref state.NetworkDownloaded, byteDelta);

                var ticks    = Stopwatch.GetTimestamp();
                var previous = Interlocked.Read(ref state.LastDownloadReportTicks);
                if (!force &&
                    (ticks - previous                                                                < state.ReportIntervalTicks ||
                     Interlocked.CompareExchange(ref state.LastDownloadReportTicks, ticks, previous) != previous))
                    return;

                var elapsedTicks = ticks - state.DownloadStartTicks;
                var speed = elapsedTicks <= 0 ?
                                0 :
                                Math.Max(0, Interlocked.Read(ref state.NetworkDownloaded)) * Stopwatch.Frequency / elapsedTicks;

                progress?.Report
                (
                    new()
                    {
                        PhaseText      = $"正在下载更新包{packagePhaseSuffix}",
                        CurrentFile    = fileName,
                        Progress       = Math.Clamp(current, 0, totalDownload),
                        Total          = totalDownload,
                        Speed          = speed,
                        IsByteProgress = true
                    }
                );
            }
        }

        Log.Information
        (
            "[V3Patch] V3 更新安装流程完成, 原位安装 {InPlaceFiles} 个文件, 全量重建 {RebuildFiles} 个文件, 跳过字节 {SkippedBytes}, 写入字节 {WrittenBytes}, 累计预检 {PrecheckMs} ms, 累计合并 {MergeMs} ms",
            state.InPlaceFileCount,
            state.RebuildFileCount,
            state.TotalSkippedBytes,
            state.TotalWrittenBytes,
            ToMilliseconds(Interlocked.Read(ref state.PrecheckTicks)),
            ToMilliseconds(Interlocked.Read(ref state.MergeTicks))
        );
    }

    private static PatchManifest ParsePatchManifest
    (
        XDocument document
    )
    {
        var emptyItems  = ReadManifestPairs(document, "EmptyPathSubItem");
        var deleteItems = ReadManifestKeys(document, "DelPathSubItem");
        var newItems    = ReadManifestPairs(document, "NewPathSubItem");
        var deltaItems  = ReadManifestPairs(document, "DeltaPathSubItem");
        var resultMd5   = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var pair in ReadManifestPairs(document, "ResultMD5SubItem"))
        {
            if (GamePathNormalizer.TryNormalizeGameRelativePath(pair.Key, out var gameRelativePath))
                resultMd5[gameRelativePath] = pair.Value;
        }

        return new(emptyItems, deleteItems, newItems, deltaItems, resultMd5);
    }

    private static List<KeyValuePair<string, string>> ReadManifestPairs
    (
        XDocument document,
        string    elementName
    ) =>
    [
        .. document.Descendants(elementName)
                   .Select
                   (element => new KeyValuePair<string, string>
                        (element.Attribute("Key")?.Value ?? string.Empty, element.Attribute("Value")?.Value ?? string.Empty)
                   )
                   .Where(item => !string.IsNullOrWhiteSpace(item.Key) && !string.IsNullOrWhiteSpace(item.Value))
    ];

    private static List<string> ReadManifestKeys
    (
        XDocument document,
        string    elementName
    ) =>
    [
        .. document.Descendants(elementName)
                   .Select(element => element.Attribute("Key")?.Value ?? string.Empty)
                   .Where(key => !string.IsNullOrWhiteSpace(key))
    ];

    private static List<ResolvedArchiveItem> ResolveGameArchiveItems
    (
        List<KeyValuePair<string, string>>     items,
        Dictionary<string, ArchiveEntrySource> archiveEntries,
        string                                 category
    )
    {
        var resolved = new List<ResolvedArchiveItem>(items.Count);

        foreach (var item in items)
        {
            if (!GamePathNormalizer.TryNormalizeGameRelativePath(item.Key, out var gameRelativePath))
            {
                Log.Warning("[V3Patch] 跳过非游戏目录{Category}更新项 {Path}", category, item.Key);
                continue;
            }

            var entryPath = item.Value.Replace('\\', '/');

            if (!archiveEntries.TryGetValue(entryPath, out var source))
            {
                if (category == "空文件")
                {
                    resolved.Add(new(item.Key, gameRelativePath, null));
                    continue;
                }

                throw new FileNotFoundException($"更新包缺少{category}: {entryPath}");
            }

            resolved.Add(new(item.Key, gameRelativePath, source));
        }

        return resolved;
    }

    private static List<ResolvedDeleteItem> ResolveGameDeleteItems
    (
        List<string> keys
    )
    {
        var resolved = new List<ResolvedDeleteItem>(keys.Count);

        foreach (var key in keys)
        {
            if (!GamePathNormalizer.TryNormalizeGameRelativePath(key, out var gameRelativePath))
            {
                Log.Warning("[V3Patch] 跳过非游戏目录删除项 {Path}", key);
                continue;
            }

            resolved.Add(new(key, gameRelativePath));
        }

        return resolved;
    }

    private static string ResolveExpectedMd5
    (
        string                             gameRelativePath,
        bool                               isFinalHop,
        Dictionary<string, SourceFileInfo> sourceFiles,
        Dictionary<string, string>         resultMd5Map,
        string                             targetGameVersion
    )
    {
        if (isFinalHop && sourceFiles.TryGetValue(gameRelativePath, out var sourceFile) && !string.IsNullOrWhiteSpace(sourceFile.Md5))
            return sourceFile.Md5;

        if (resultMd5Map.TryGetValue(gameRelativePath, out var hopMd5) && !string.IsNullOrWhiteSpace(hopMd5))
            return hopMd5;

        if (string.Equals(gameRelativePath, "game/ffxivgame.ver", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(targetGameVersion))
            return Convert.ToHexString(MD5.HashData(Encoding.ASCII.GetBytes(targetGameVersion)));

        return string.Empty;
    }

    private static void ClearReadOnlyAttribute
    (
        string path
    )
    {
        if (!File.Exists(path))
            return;

        var attributes = File.GetAttributes(path);

        if ((attributes & FileAttributes.ReadOnly) != 0)
            File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
    }

    private static void TryDeleteFile
    (
        string path
    )
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning(ex, "[V3Patch] 无法删除临时文件 {Path}", path);
        }
    }

    private static bool DigestMatches
    (
        VCDIFFApplyResult result,
        string            expectedMd5
    )
    {
        if (string.IsNullOrWhiteSpace(expectedMd5))
            return true;

        return result.Digest.Length >= 16 && string.Equals(Convert.ToHexString(result.Digest.AsSpan(0, 16)), expectedMd5, StringComparison.OrdinalIgnoreCase);
    }

    internal static string[] BuildPackageFilePaths
    (
        string                              packageDirectory,
        IReadOnlyList<GamePackageFileEntry> entries
    )
    {
        var paths     = new string[entries.Count];
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var entryIndex = 0; entryIndex < entries.Count; entryIndex++)
        {
            var entry    = entries[entryIndex];
            var fileName = Path.GetFileName(entry.Path.Replace('\\', '/'));

            if (string.IsNullOrWhiteSpace(fileName))
                fileName = Path.GetFileName(entry.URL.Replace('\\', '/'));

            foreach (var invalidChar in Path.GetInvalidFileNameChars())
                fileName = fileName.Replace(invalidChar, '_');

            if (string.IsNullOrWhiteSpace(fileName))
                throw new InvalidDataException($"V3 更新包文件名无效: {entry.URL}");

            var uniqueName = fileName;

            if (!usedNames.Add(uniqueName))
            {
                uniqueName = $"{entryIndex:D4}_{fileName}";

                while (!usedNames.Add(uniqueName))
                    uniqueName = $"{entryIndex:D4}_{uniqueName}";
            }

            paths[entryIndex] = Path.Combine(packageDirectory, uniqueName);
        }

        return paths;
    }

    private static List<Uri> BuildDownloadUrls
    (
        string          relativeURL,
        params string[] baseURLs
    )
    {
        var urls           = new List<Uri>();
        var seen           = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var hasAbsoluteURL = Uri.TryCreate(relativeURL, UriKind.Absolute, out var absoluteURL);

        foreach (var baseURL in baseURLs)
        {
            if (string.IsNullOrWhiteSpace(baseURL) && !hasAbsoluteURL)
                continue;

            var sourceURL = hasAbsoluteURL ?
                                absoluteURL! :
                                new Uri(new Uri(baseURL.TrimEnd('/') + "/"), relativeURL.TrimStart('/'));
            var signedURL = CDNLinkSigner.Sign(sourceURL);

            if (seen.Add(signedURL.AbsoluteUri))
                urls.Add(signedURL);
        }

        if (urls.Count == 0 && hasAbsoluteURL)
            urls.Add(CDNLinkSigner.Sign(absoluteURL!));

        return urls.Count > 0 ?
                   urls :
                   throw new InvalidDataException($"V3 下载地址无效: {relativeURL}");
    }

    private async Task<string> DownloadStringAsync
    (
        IReadOnlyList<Uri> sourceURLs,
        CancellationToken  cancellationToken
    )
    {
        Exception? lastException = null;

        foreach (var sourceURL in sourceURLs)
        {
            try
            {
                return await client.GetStringAsync(sourceURL, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when
                (!cancellationToken.IsCancellationRequested && ex is HttpRequestException or IOException or TaskCanceledException)
            {
                lastException = ex;
                Log.Warning(ex, "[V3Patch] 元数据下载失败, 尝试备用地址 {Url}", sourceURL.GetLeftPart(UriPartial.Path));
            }
        }

        throw new IOException("V3 元数据下载失败", lastException);
    }

    private async Task DownloadFileAsync
    (
        IReadOnlyList<Uri> sourceURLs,
        string             targetPath,
        string             expectedMd5,
        long               expectedSize,
        Action<long>       reportProgress,
        CancellationToken  cancellationToken
    )
    {
        Directory.CreateDirectory(Path.GetDirectoryName(targetPath) ?? throw new InvalidOperationException());

        var        tempPath      = string.Concat(targetPath, TEMP_EXTENSION);
        Exception? lastException = null;

        foreach (var sourceURL in sourceURLs)
        {
            var complete       = false;
            var fileDownloaded = 0L;

            try
            {
                var downloadTicks = Stopwatch.GetTimestamp();
                Log.Information
                (
                    "[V3Patch] 开始下载更新包文件 {FileName}, 地址 {Url}, 目标 {TargetPath}, 期望 MD5 {Md5}",
                    Path.GetFileName(targetPath),
                    sourceURL.GetLeftPart(UriPartial.Path),
                    targetPath,
                    expectedMd5
                );

                using var response = await client.GetAsync(sourceURL, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();

                var contentLength = response.Content.Headers.ContentLength;
                if (contentLength.HasValue && contentLength.Value != expectedSize)
                    throw new InvalidDataException($"更新包大小不符: {Path.GetFileName(targetPath)}, 期望 {expectedSize}, 实际 {contentLength.Value}");

                var buffer = ArrayPool<byte>.Shared.Rent(FILE_STREAM_BUFFER_SIZE);

                try
                {
                    await using var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                    await using var target = new FileStream
                    (
                        tempPath,
                        new FileStreamOptions
                        {
                            Mode              = FileMode.Create,
                            Access            = FileAccess.Write,
                            Share             = FileShare.None,
                            BufferSize        = FILE_STREAM_BUFFER_SIZE,
                            Options           = FileOptions.Asynchronous | FileOptions.SequentialScan,
                            PreallocationSize = expectedSize
                        }
                    );
                    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.MD5);

                    while (true)
                    {
                        var read = await source.ReadAsync(buffer.AsMemory(0, FILE_STREAM_BUFFER_SIZE), cancellationToken).ConfigureAwait(false);
                        if (read == 0)
                            break;

                        await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                        hash.AppendData(buffer.AsSpan(0, read));
                        fileDownloaded += read;
                        reportProgress(read);
                    }

                    await target.FlushAsync(cancellationToken).ConfigureAwait(false);

                    if (fileDownloaded != expectedSize)
                        throw new InvalidDataException($"更新包大小不符: {Path.GetFileName(targetPath)}, 期望 {expectedSize}, 实际 {fileDownloaded}");

                    var actualMd5 = Convert.ToHexString(hash.GetHashAndReset());
                    if (!string.IsNullOrWhiteSpace(expectedMd5) && !string.Equals(actualMd5, expectedMd5, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException($"更新包校验失败: {Path.GetFileName(targetPath)}");
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                }

                File.Move(tempPath, targetPath, true);
                Log.Information
                    ("[V3Patch] 更新包文件下载完成 {FileName}, 耗时 {ElapsedMs} ms", Path.GetFileName(targetPath), Stopwatch.GetElapsedTime(downloadTicks).TotalMilliseconds);
                complete = true;
                return;
            }
            catch (Exception ex) when
                (!cancellationToken.IsCancellationRequested && ex is HttpRequestException or IOException or InvalidDataException or TaskCanceledException)
            {
                lastException = ex;
                if (fileDownloaded != 0)
                    reportProgress(-fileDownloaded);

                Log.Warning(ex, "[V3Patch] 更新包文件下载失败, 尝试备用地址 {Url}", sourceURL.GetLeftPart(UriPartial.Path));
            }
            finally
            {
                if (!complete)
                {
                    try
                    {
                        File.Delete(tempPath);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        Log.Warning(ex, "[V3Patch] 无法删除更新包临时文件 {Path}", tempPath);
                    }
                }
            }
        }

        throw new IOException($"更新包文件下载失败: {Path.GetFileName(targetPath)}", lastException);
    }

    private static async Task<bool> IsFileValidAsync
    (
        string            filePath,
        string            expectedMd5,
        CancellationToken cancellationToken
    )
    {
        if (string.IsNullOrWhiteSpace(expectedMd5))
            return true;

        await using var stream     = File.OpenRead(filePath);
        var             directHash = await MD5.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return string.Equals(Convert.ToHexString(directHash), expectedMd5, StringComparison.OrdinalIgnoreCase);
    }

    private static double ToMilliseconds
    (
        long stopwatchTicks
    ) =>
        (double)stopwatchTicks * 1000 / Stopwatch.Frequency;

    private sealed record SourceFileInfo
    (
        long   Size,
        string Md5,
        string DownloadPath
    );

    private sealed record ArchiveEntrySource
    (
        int    PackageFileIndex,
        string EntryName
    );

    private sealed record ResolvedArchiveItem
    (
        string              TargetRelativePath,
        string              GameRelativePath,
        ArchiveEntrySource? Source
    );

    private sealed record ResolvedDeleteItem
    (
        string TargetRelativePath,
        string GameRelativePath
    );

    private sealed record PatchManifest
    (
        List<KeyValuePair<string, string>> EmptyItems,
        List<string>                       DeleteItems,
        List<KeyValuePair<string, string>> NewItems,
        List<KeyValuePair<string, string>> DeltaItems,
        Dictionary<string, string>         ResultMd5Map
    );

    private sealed class InlineProgress<T>
    (
        Action<T> callback
    ) : IProgress<T>
    {
        public void Report
        (
            T value
        ) =>
            callback(value);
    }

    private sealed class PackageApplyState
    {
        public long Applied;
        public long Downloaded;
        public long DownloadStartTicks;
        public long LastApplyReportTicks;
        public long LastDownloadReportTicks;
        public long MergeTicks;
        public long NetworkDownloaded;
        public long PrecheckTicks;
        public long ReportIntervalTicks;
        public long TotalSkippedBytes;
        public long TotalWrittenBytes;
        public int  InPlaceFileCount;
        public int  RebuildFileCount;
        public int  ReusedPackageFileCount;

        public SemaphoreSlim LargeFileGate { get; } = new(1, 1);

        public void BeginPackage
        (
            TimeSpan progressUpdateInterval
        )
        {
            Downloaded              = 0;
            NetworkDownloaded       = 0;
            LastDownloadReportTicks = 0;
            DownloadStartTicks      = Stopwatch.GetTimestamp();
            ReportIntervalTicks     = Stopwatch.Frequency * Math.Max(1, (int)progressUpdateInterval.TotalMilliseconds) / 1000;
            ReusedPackageFileCount  = 0;
            Applied                 = 0;
            LastApplyReportTicks    = 0;
        }
    }

    #region Constants

    private const int    FILE_STREAM_BUFFER_SIZE          = 131072;
    private const int    MAX_PACKAGE_DOWNLOAD_CONCURRENCY = 4;
    private const int    MAX_CONCURRENT_MERGES            = 4;
    private const long   SMALL_FILE_MD5_THRESHOLD         = 16L * 1024 * 1024;
    private const long   LARGE_FILE_THRESHOLD             = 64L * 1024 * 1024;
    private const string TEMP_EXTENSION                   = ".tmp";
    private const string USER_AGENT                       = "FF14v3autopatch";

    #endregion
}
