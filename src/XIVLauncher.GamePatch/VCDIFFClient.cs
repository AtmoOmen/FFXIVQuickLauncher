using System.IO.Compression;
using System.Text;
using Serilog;

namespace XIVLauncher.GamePatch;

public sealed class VCDIFFClient : IDisposable
{
    private readonly NativeXdeltaBridge?  directBridge;
    private readonly VCDIFFWorkerChannel? workerChannel;
    private readonly SemaphoreSlim        workerGate;

    private bool isDisposed;

    public VCDIFFClient
    (
        string  workerExecutablePath,
        string? dotnetRootPath = null,
        bool    asAdmin        = false
    )
    {
        workerGate = new(1, 1);

        if (asAdmin)
            workerChannel = new VCDIFFWorkerChannel(workerExecutablePath, dotnetRootPath, true);
        else
            directBridge = new NativeXdeltaBridge(NativeXdeltaBridge.ResolveLibraryPath(Path.GetDirectoryName(workerExecutablePath) ?? AppContext.BaseDirectory));
    }

    public void Dispose()
    {
        if (isDisposed)
            return;

        isDisposed = true;

        workerChannel?.Dispose();
        directBridge?.Dispose();
        workerGate.Dispose();
    }

    public async Task<VCDIFFApplyResult> ApplyVCDIFFAsync
    (
        string             sourceFile,
        string             targetFile,
        string             archivePath,
        string             entryName,
        long               expectedSize,
        bool               allowInPlace,
        bool               computeMd5,
        IProgress<double>? progress,
        CancellationToken  cancellationToken
    )
    {
        if (directBridge != null)
        {
            var deltaData = await ReadArchiveEntryAsync(archivePath, entryName, cancellationToken).ConfigureAwait(false);

            return directBridge.Apply(sourceFile, deltaData, targetFile, expectedSize, allowInPlace, computeMd5, progress, cancellationToken);
        }

        var requestData = BuildArchiveRequest
        (
            sourceFile,
            targetFile,
            archivePath,
            entryName,
            expectedSize,
            allowInPlace,
            computeMd5
        );

        return await SendRequestAsync(sourceFile, targetFile, requestData, cancellationToken).ConfigureAwait(false);
    }

    public async Task<VCDIFFApplyResult> ApplyVCDIFFAsync
    (
        string               sourceFile,
        string               targetFile,
        ReadOnlyMemory<byte> deltaData,
        long                 expectedSize,
        bool                 allowInPlace,
        bool                 computeMd5,
        IProgress<double>?   progress,
        CancellationToken    cancellationToken
    )
    {
        if (directBridge != null)
            return directBridge.Apply(sourceFile, deltaData.Span, targetFile, expectedSize, allowInPlace, computeMd5, progress, cancellationToken);

        var requestData = BuildMemoryRequest(sourceFile, targetFile, expectedSize, allowInPlace, computeMd5, deltaData.Span);

        return await SendRequestAsync(sourceFile, targetFile, requestData, cancellationToken).ConfigureAwait(false);
    }

    private async Task<VCDIFFApplyResult> SendRequestAsync
    (
        string            sourceFile,
        string            targetFile,
        byte[]            requestData,
        CancellationToken cancellationToken
    )
    {
        Log.Information
        (
            "[VCDIFFClient] 请求 V3 差分合并, 源 {SourceFile}, 请求大小 {RequestSize}, 目标 {TargetFile}",
            sourceFile,
            requestData.Length,
            targetFile
        );

        await workerGate.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            var channel   = workerChannel ?? throw new InvalidOperationException();
            var rpcBuffer = channel.EnsureStarted();
            var response  = await rpcBuffer.RemoteRequestAsync(requestData, REQUEST_TIMEOUT_MS, cancellationToken).ConfigureAwait(false);

            cancellationToken.ThrowIfCancellationRequested();

            if (!response.Success)
            {
                if (channel.WorkerProcess is { HasExited: true } exitedWorkerProcess)
                    throw new IOException($"V3 差分进程在响应前退出，退出码 {exitedWorkerProcess.ExitCode}");

                throw new TimeoutException("V3 差分进程未在预期时间内返回响应");
            }

            if (response.Data is null || response.Data.Length < sizeof(int))
                throw new IOException("V3 差分进程返回了空响应");

            return ParseResponse(targetFile, response.Data);
        }
        finally
        {
            workerGate.Release();
        }
    }

    private static VCDIFFApplyResult ParseResponse
    (
        string targetFile,
        byte[] responseData
    )
    {
        using var reader = new BinaryReader(new MemoryStream(responseData));
        var       result = reader.ReadInt32();

        if (result == RESULT_ERROR)
            throw new IOException($"V3 差分合并失败: {reader.ReadString()}");

        if (result != RESULT_PASS)
            throw new InvalidOperationException("未知的 V3 差分结果码");

        var usedInPlace      = reader.ReadInt32() != 0;
        var totalTargetBytes = reader.ReadInt64();
        var skippedBytes     = reader.ReadInt64();
        var writtenBytes     = reader.ReadInt64();
        var totalWindows     = reader.ReadInt32();
        var modifiedWindows  = reader.ReadInt32();
        var digestLength     = reader.ReadInt32();

        if (digestLength < 0)
            throw new InvalidDataException("V3 差分摘要长度无效");

        var digest = digestLength > 0 ?
                         reader.ReadBytes(digestLength) :
                         [];

        if (digest.Length != digestLength)
            throw new EndOfStreamException("V3 差分摘要不完整");

        Log.Information
        (
            "[VCDIFFClient] V3 差分合并完成 {TargetFile}, 原位 {UsedInPlace}, 跳过 {SkippedBytes}, 写入 {WrittenBytes}",
            targetFile,
            usedInPlace,
            skippedBytes,
            writtenBytes
        );

        return new VCDIFFApplyResult
        {
            UsedInPlace      = usedInPlace,
            TotalTargetBytes = totalTargetBytes,
            SkippedBytes     = skippedBytes,
            WrittenBytes     = writtenBytes,
            TotalWindows     = totalWindows,
            ModifiedWindows  = modifiedWindows,
            Digest           = digest
        };
    }

    private static async Task<byte[]> ReadArchiveEntryAsync
    (
        string            archivePath,
        string            entryName,
        CancellationToken cancellationToken
    )
    {
        await using var stream  = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, true);
        await using var archive = new ZipArchive(stream, ZipArchiveMode.Read, true);
        var             entry   = archive.GetEntry(entryName) ?? throw new FileNotFoundException($"更新包缺少差分文件: {entryName}", entryName);

        if (entry.Length > int.MaxValue)
            throw new InvalidDataException($"V3 差分文件过大: {entryName}");

        var buffer = GC.AllocateUninitializedArray<byte>((int)entry.Length);

        await using var entryStream = await entry.OpenAsync(cancellationToken).ConfigureAwait(false);

        var readTotal = 0;

        while (readTotal < buffer.Length)
        {
            var read = await entryStream.ReadAsync(buffer.AsMemory(readTotal), cancellationToken).ConfigureAwait(false);

            if (read == 0)
                throw new EndOfStreamException($"V3 差分数据提前结束: {entryName}");

            readTotal += read;
        }

        return buffer;
    }

    internal static byte[] BuildArchiveRequest
    (
        string sourceFile,
        string targetFile,
        string archivePath,
        string entryName,
        long   expectedSize,
        bool   allowInPlace,
        bool   computeMd5
    )
    {
        var stream = new MemoryStream();

        using (var writer = new BinaryWriter(stream, Encoding.UTF8, true))
        {
            writer.Write(ARCHIVE_OPCODE);
            writer.Write(sourceFile);
            writer.Write(targetFile);
            writer.Write(archivePath);
            writer.Write(entryName);
            writer.Write(expectedSize);
            writer.Write
            (
                allowInPlace ?
                    1 :
                    0
            );
            writer.Write
            (
                computeMd5 ?
                    1 :
                    0
            );
        }

        return stream.ToArray();
    }

    internal static byte[] BuildMemoryRequest
    (
        string             sourceFile,
        string             targetFile,
        long               expectedSize,
        bool               allowInPlace,
        bool               computeMd5,
        ReadOnlySpan<byte> deltaData
    )
    {
        var stream = new MemoryStream();

        using (var writer = new BinaryWriter(stream, Encoding.UTF8, true))
        {
            writer.Write(MEMORY_OPCODE);
            writer.Write(sourceFile);
            writer.Write(targetFile);
            writer.Write(expectedSize);
            writer.Write
            (
                allowInPlace ?
                    1 :
                    0
            );
            writer.Write
            (
                computeMd5 ?
                    1 :
                    0
            );
            writer.Write(deltaData.Length);
            writer.Write(deltaData);
        }

        return stream.ToArray();
    }

    #region Constants

    internal const int MEMORY_OPCODE      = 0;
    internal const int ARCHIVE_OPCODE     = 1;
    internal const int RESULT_PASS        = 0;
    internal const int RESULT_ERROR       = 2;
    internal const int MD5_SIZE           = 16;
    private const  int REQUEST_TIMEOUT_MS = 864000000;

    #endregion
}
