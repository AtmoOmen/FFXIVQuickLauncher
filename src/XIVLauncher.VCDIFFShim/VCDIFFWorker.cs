using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using Serilog;
using SharedMemory;
using XIVLauncher.GamePatch;

namespace XIVLauncher.VCDIFFShim;

public class VCDIFFWorker : IDisposable
{
    private readonly Process            parentProcess;
    private readonly RpcBuffer          rpcBuffer;
    private readonly NativeXdeltaBridge bridge;
    private          bool               isDisposed;

    public VCDIFFWorker
    (
        int    monitorProcessId,
        string channelName
    )
    {
        parentProcess = Process.GetProcessById(monitorProcessId);
        rpcBuffer     = new(channelName, HandleRequestAsync);
        bridge        = new NativeXdeltaBridge(NativeXdeltaBridge.ResolveLibraryPath(AppContext.BaseDirectory));
    }

    public void Dispose()
    {
        if (isDisposed)
            return;

        rpcBuffer.Dispose();
        bridge.Dispose();

        isDisposed = true;

        GC.SuppressFinalize(this);
    }

    public void Run()
    {
        try
        {
            parentProcess.WaitForExit();
        }
        catch (OperationCanceledException)
        {
            Log.Debug("[VCDIFFShim] 父进程等待已取消");
        }
        finally
        {
            Dispose();
        }
    }

    private Task<byte[]> HandleRequestAsync
    (
        ulong   _,
        byte[]? data
    )
    {
        try
        {
            if (data is null || data.Length == 0)
                return Task.FromResult(BuildEmptyResponse());

            using var reader = new BinaryReader(new MemoryStream(data));
            var       opcode = reader.ReadInt32();

            return Task.FromResult
            (
                opcode switch
                {
                    VCDIFFClient.ARCHIVE_OPCODE => HandleArchiveRequest(reader),
                    VCDIFFClient.MEMORY_OPCODE  => HandleMemoryRequest(reader),
                    _                           => throw new InvalidDataException($"未知的操作码: {opcode}")
                }
            );
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[VCDIFFShim] 差分合并失败");
            return Task.FromResult(BuildErrorResponse(ex.ToString()));
        }
    }

    private byte[] HandleArchiveRequest
    (
        BinaryReader reader
    )
    {
        var sourceFile   = reader.ReadString();
        var targetFile   = reader.ReadString();
        var archivePath  = reader.ReadString();
        var entryName    = reader.ReadString();
        var expectedSize = reader.ReadInt64();
        var allowInPlace = reader.ReadInt32() != 0;
        var computeMd5   = reader.ReadInt32() != 0;

        Log.Information
        (
            "[VCDIFFShim] 收到差分合并请求, 源 {SourceFile}, 目标 {TargetFile}, 压缩包 {ArchivePath}, 条目 {EntryName}",
            sourceFile,
            targetFile,
            archivePath,
            entryName
        );

        var deltaData = ReadArchiveEntry(archivePath, entryName);
        var result    = bridge.Apply(sourceFile, deltaData, targetFile, expectedSize, allowInPlace, computeMd5, null, CancellationToken.None);

        return BuildSuccessResponse(result);
    }

    private byte[] HandleMemoryRequest
    (
        BinaryReader reader
    )
    {
        var sourceFile   = reader.ReadString();
        var targetFile   = reader.ReadString();
        var expectedSize = reader.ReadInt64();
        var allowInPlace = reader.ReadInt32() != 0;
        var computeMd5   = reader.ReadInt32() != 0;
        var deltaSize    = reader.ReadInt32();

        if (deltaSize <= 0)
            throw new InvalidDataException("V3 差分数据为空");

        var deltaData = reader.ReadBytes(deltaSize);

        if (deltaData.Length != deltaSize)
            throw new InvalidDataException("V3 差分数据不完整");

        Log.Information
        (
            "[VCDIFFShim] 收到差分合并请求, 源 {SourceFile}, 差分大小 {DeltaSize}, 目标 {TargetFile}",
            sourceFile,
            deltaSize,
            targetFile
        );

        var result = bridge.Apply(sourceFile, deltaData, targetFile, expectedSize, allowInPlace, computeMd5, null, CancellationToken.None);

        return BuildSuccessResponse(result);
    }

    private static byte[] ReadArchiveEntry
    (
        string archivePath,
        string entryName
    )
    {
        using var stream  = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        var       entry   = archive.GetEntry(entryName) ?? throw new FileNotFoundException($"更新包缺少差分文件: {entryName}", entryName);

        if (entry.Length > int.MaxValue)
            throw new InvalidDataException($"V3 差分文件过大: {entryName}");

        var       buffer      = GC.AllocateUninitializedArray<byte>((int)entry.Length);
        using var entryStream = entry.Open();

        entryStream.ReadExactly(buffer);

        return buffer;
    }

    private static byte[] BuildEmptyResponse()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, true);
        writer.Write(VCDIFFClient.RESULT_PASS);
        return stream.ToArray();
    }

    private static byte[] BuildSuccessResponse
    (
        VCDIFFApplyResult result
    )
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, true);

        writer.Write(VCDIFFClient.RESULT_PASS);
        writer.Write
        (
            result.UsedInPlace ?
                1 :
                0
        );
        writer.Write(result.TotalTargetBytes);
        writer.Write(result.SkippedBytes);
        writer.Write(result.WrittenBytes);
        writer.Write(result.TotalWindows);
        writer.Write(result.ModifiedWindows);
        writer.Write(result.Digest.Length);
        writer.Write(result.Digest);

        return stream.ToArray();
    }

    private static byte[] BuildErrorResponse
    (
        string errorMessage
    )
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, true);

        writer.Write(VCDIFFClient.RESULT_ERROR);
        writer.Write(errorMessage);

        return stream.ToArray();
    }
}
