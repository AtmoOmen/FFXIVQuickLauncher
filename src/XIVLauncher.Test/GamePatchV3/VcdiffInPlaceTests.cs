using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using XIVLauncher.GamePatchV3;
using Xunit;

namespace XIVLauncher.Test.GamePatchV3;

public sealed class VcdiffInPlaceTests
{
    private const int  WINDOW_SIZE            = 16              * 1024;
    private const int  MIB                    = 1024            * 1024;
    private const int  SMALL_FILE_SIZE        = 1               * MIB;
    private const int  SMALL_WINDOW_COUNT     = SMALL_FILE_SIZE / WINDOW_SIZE;
    private const int  MEDIUM_FILE_SIZE       = 2               * MIB;
    private const int  LARGE_FILE_SIZE        = 128             * MIB;
    private const int  EXTRA_SIZE             = 2               * WINDOW_SIZE;
    private const int  TRUNCATED_SIZE         = 512             * 1024;
    private const byte VCD_SOURCE             = 1;
    private const byte VCD_ADLER32            = 4;
    private const byte CODE_ADD_VARINT        = 1;
    private const byte CODE_COPY_MODE0_VARINT = 19;
    private const long IN_PLACE_TIME_LIMIT_MS = 2000;

    [Fact]
    public void InPlace_OverwritesOnlyModifiedWindows()
    {
        using var workspace = new TempWorkspace();

        var source      = CreateContent(MEDIUM_FILE_SIZE);
        var sourcePath  = workspace.PathOf("target.bin");
        var expected    = (byte[])source.Clone();
        var windowCount = source.Length / WINDOW_SIZE;
        var plans       = new List<WindowPlan>();

        File.WriteAllBytes(sourcePath, source);

        for (var index = 0; index < windowCount; index++)
        {
            if (index is 5 or 100)
            {
                var modified = ModifyWindow(source, index);

                Buffer.BlockCopy(modified, 0, expected, index * WINDOW_SIZE, WINDOW_SIZE);
                plans.Add(new WindowPlan(modified, index * (long)WINDOW_SIZE));
            }
            else
                plans.Add(new WindowPlan(null, index * (long)WINDOW_SIZE));
        }

        var delta = BuildDelta(plans, -1);

        using var bridge = new NativeXdeltaBridge(LocateNativeLibrary());

        var result = bridge.Apply(sourcePath, delta, sourcePath, expected.Length, true, false, null, CancellationToken.None);

        Assert.True(result.UsedInPlace);
        Assert.Equal(windowCount,                  result.TotalWindows);
        Assert.Equal(2,                            result.ModifiedWindows);
        Assert.Equal(expected.Length - EXTRA_SIZE, result.SkippedBytes);
        Assert.Equal(EXTRA_SIZE,                   result.WrittenBytes);
        Assert.Equal(expected,                     File.ReadAllBytes(sourcePath));
    }

    [Fact]
    public void InPlace_ExtendsFile()
    {
        using var workspace = new TempWorkspace();

        var source     = CreateContent(SMALL_FILE_SIZE);
        var extra      = CreateContent(EXTRA_SIZE);
        var sourcePath = workspace.PathOf("target.bin");
        var expected   = new byte[SMALL_FILE_SIZE + EXTRA_SIZE];
        var plans      = new List<WindowPlan>();

        Buffer.BlockCopy(source, 0, expected, 0,               SMALL_FILE_SIZE);
        Buffer.BlockCopy(extra,  0, expected, SMALL_FILE_SIZE, EXTRA_SIZE);

        File.WriteAllBytes(sourcePath, source);

        for (var index = 0; index < SMALL_WINDOW_COUNT; index++)
            plans.Add(new WindowPlan(null, index * (long)WINDOW_SIZE));

        for (var index = 0; index < EXTRA_SIZE / WINDOW_SIZE; index++)
        {
            var window = new byte[WINDOW_SIZE];

            Buffer.BlockCopy(extra, index * WINDOW_SIZE, window, 0, WINDOW_SIZE);
            plans.Add(new WindowPlan(window, 0));
        }

        var delta = BuildDelta(plans, -1);

        using var bridge = new NativeXdeltaBridge(LocateNativeLibrary());

        var result = bridge.Apply(sourcePath, delta, sourcePath, expected.Length, true, false, null, CancellationToken.None);

        Assert.True(result.UsedInPlace);
        Assert.Equal(EXTRA_SIZE, result.WrittenBytes);
        Assert.Equal(expected,   File.ReadAllBytes(sourcePath));
    }

    [Fact]
    public void InPlace_TruncatesFile()
    {
        using var workspace = new TempWorkspace();

        var source     = CreateContent(SMALL_FILE_SIZE);
        var sourcePath = workspace.PathOf("target.bin");
        var expected   = new byte[TRUNCATED_SIZE];
        var plans      = new List<WindowPlan>();

        Buffer.BlockCopy(source, 0, expected, 0, TRUNCATED_SIZE);

        File.WriteAllBytes(sourcePath, source);

        for (var index = 0; index < TRUNCATED_SIZE / WINDOW_SIZE; index++)
            plans.Add(new WindowPlan(null, index * (long)WINDOW_SIZE));

        var delta = BuildDelta(plans, -1);

        using var bridge = new NativeXdeltaBridge(LocateNativeLibrary());

        var result = bridge.Apply(sourcePath, delta, sourcePath, expected.Length, true, false, null, CancellationToken.None);

        Assert.True(result.UsedInPlace);
        Assert.Equal(0L,             result.WrittenBytes);
        Assert.Equal(TRUNCATED_SIZE, result.SkippedBytes);
        Assert.Equal(expected,       File.ReadAllBytes(sourcePath));
    }

    [Fact]
    public void FallsBackWhenSourceOffsetsShifted()
    {
        using var workspace = new TempWorkspace();

        var source     = CreateContent(SMALL_FILE_SIZE);
        var sourcePath = workspace.PathOf("target.bin");
        var expected   = new byte[source.Length];
        var plans      = new List<WindowPlan>();

        for (var index = 0; index < SMALL_WINDOW_COUNT; index++)
        {
            Buffer.BlockCopy(source, 0, expected, index * WINDOW_SIZE, WINDOW_SIZE);
            plans.Add(new WindowPlan(null, 0));
        }

        File.WriteAllBytes(sourcePath, source);

        var delta = BuildDelta(plans, -1);

        using var bridge = new NativeXdeltaBridge(LocateNativeLibrary());

        var result = bridge.Apply(sourcePath, delta, sourcePath, expected.Length, true, false, null, CancellationToken.None);

        Assert.False(result.UsedInPlace);
        Assert.False(File.Exists(sourcePath + ".tmp"));
        Assert.Equal(expected, File.ReadAllBytes(sourcePath));

        File.WriteAllBytes(sourcePath, source);

        var digestResult = bridge.Apply(sourcePath, delta, sourcePath, expected.Length, true, true, null, CancellationToken.None);

        Assert.False(digestResult.UsedInPlace);
        Assert.True(NativeXdeltaBridge.DigestMatches(digestResult.Digest, Convert.ToHexString(MD5.HashData(expected))));
    }

    [Fact]
    public void ChecksumMismatchLeavesTargetUntouched()
    {
        using var workspace = new TempWorkspace();

        var source      = CreateContent(MEDIUM_FILE_SIZE);
        var sourcePath  = workspace.PathOf("target.bin");
        var windowCount = source.Length / WINDOW_SIZE;
        var plans       = new List<WindowPlan>();

        File.WriteAllBytes(sourcePath, source);

        for (var index = 0; index < windowCount; index++)
        {
            plans.Add
            (
                new WindowPlan
                (
                    index == 5 ?
                        ModifyWindow(source, index) :
                        null,
                    index * (long)WINDOW_SIZE
                )
            );
        }

        var delta = BuildDelta(plans, 5);

        using var bridge = new NativeXdeltaBridge(LocateNativeLibrary());

        var thrown = Assert.Throws<IOException>(() => bridge.Apply(sourcePath, delta, sourcePath, source.Length, true, false, null, CancellationToken.None));

        Assert.Contains("checksum mismatch", thrown.Message, StringComparison.Ordinal);
        Assert.Equal(source, File.ReadAllBytes(sourcePath));
    }

    [Fact]
    public async Task ConcurrentCallsIsolateFailures()
    {
        using var workspace = new TempWorkspace();

        var root  = workspace.Root;
        var tasks = new List<Task>();

        for (var index = 0; index < 6; index++)
        {
            var slot       = index;
            var shouldFail = slot % 2 == 1;

            tasks.Add(Task.Run(() => RunConcurrentCase(root, slot, shouldFail)));
        }

        await Task.WhenAll(tasks);
    }

    [Fact]
    public void LargeFileWritesOnlyChangedBytes()
    {
        using var workspace = new TempWorkspace();

        var source      = CreateContent(LARGE_FILE_SIZE);
        var sourcePath  = workspace.PathOf("target.bin");
        var windowCount = source.Length / WINDOW_SIZE;
        var expected    = (byte[])source.Clone();
        var plans       = new List<WindowPlan>();

        for (var index = 0; index < windowCount; index++)
        {
            if (index is 1000 or 5000)
            {
                var modified = ModifyWindow(source, index);

                Buffer.BlockCopy(modified, 0, expected, index * WINDOW_SIZE, WINDOW_SIZE);
                plans.Add(new WindowPlan(modified, index * (long)WINDOW_SIZE));
            }
            else
                plans.Add(new WindowPlan(null, index * (long)WINDOW_SIZE));
        }

        var delta = BuildDelta(plans, -1);

        File.WriteAllBytes(sourcePath, source);

        using var bridge = new NativeXdeltaBridge(LocateNativeLibrary());

        var stopwatch = Stopwatch.StartNew();
        var result    = bridge.Apply(sourcePath, delta, sourcePath, expected.Length, true, false, null, CancellationToken.None);

        stopwatch.Stop();

        Assert.True(result.UsedInPlace);
        Assert.Equal(2,                            result.ModifiedWindows);
        Assert.Equal(EXTRA_SIZE,                   result.WrittenBytes);
        Assert.Equal(expected.Length - EXTRA_SIZE, result.SkippedBytes);
        Assert.True(stopwatch.ElapsedMilliseconds < IN_PLACE_TIME_LIMIT_MS, $"原位应用耗时 {stopwatch.ElapsedMilliseconds} ms");
        Assert.Equal(Convert.ToHexString(MD5.HashData(expected)), Convert.ToHexString(MD5.HashData(File.ReadAllBytes(sourcePath))));
    }

    private static void RunConcurrentCase
    (
        string root,
        int    slot,
        bool   shouldFail
    )
    {
        var source      = CreateContent(SMALL_FILE_SIZE);
        var sourcePath  = Path.Combine(root, $"concurrent-{slot}.bin");
        var windowCount = source.Length / WINDOW_SIZE;
        var expected    = (byte[])source.Clone();
        var plans       = new List<WindowPlan>();

        for (var index = 0; index < windowCount; index++)
        {
            if (index == 7)
            {
                var modified = ModifyWindow(source, index);

                Buffer.BlockCopy(modified, 0, expected, index * WINDOW_SIZE, WINDOW_SIZE);
                plans.Add(new WindowPlan(modified, index * (long)WINDOW_SIZE));
            }
            else
                plans.Add(new WindowPlan(null, index * (long)WINDOW_SIZE));
        }

        var delta = BuildDelta
        (
            plans,
            shouldFail ?
                7 :
                -1
        );

        File.WriteAllBytes(sourcePath, source);

        using var bridge = new NativeXdeltaBridge(LocateNativeLibrary());

        if (shouldFail)
        {
            Assert.Throws<IOException>(() => bridge.Apply(sourcePath, delta, sourcePath, source.Length, true, false, null, CancellationToken.None));
            Assert.Equal(source, File.ReadAllBytes(sourcePath));

            return;
        }

        var result = bridge.Apply(sourcePath, delta, sourcePath, expected.Length, true, false, null, CancellationToken.None);

        Assert.True(result.UsedInPlace);
        Assert.Equal(1,        result.ModifiedWindows);
        Assert.Equal(expected, File.ReadAllBytes(sourcePath));
    }

    private static byte[] BuildDelta
    (
        IReadOnlyList<WindowPlan> windows,
        int                       corruptWindowIndex
    )
    {
        using var stream = new MemoryStream();

        stream.WriteByte(0xD6);
        stream.WriteByte(0xC3);
        stream.WriteByte(0xC4);
        stream.WriteByte(0x00);
        stream.WriteByte(0x00);

        for (var index = 0; index < windows.Count; index++)
        {
            var (addData, sourcePosition) = windows[index];
            var body = new List<byte>();

            if (addData == null)
            {
                var instructions = new List<byte> { CODE_COPY_MODE0_VARINT };
                var addresses    = new List<byte>();

                WriteVarint(instructions, WINDOW_SIZE);
                WriteVarint(addresses,    0);

                WriteVarint(body, WINDOW_SIZE);
                body.Add(0);
                WriteVarint(body, 0);
                WriteVarint(body, (ulong)instructions.Count);
                WriteVarint(body, (ulong)addresses.Count);
                body.AddRange(instructions);
                body.AddRange(addresses);

                stream.WriteByte(VCD_SOURCE);
                WriteVarint(stream, WINDOW_SIZE);
                WriteVarint(stream, (ulong)sourcePosition);
            }
            else
            {
                var instructions = new List<byte> { CODE_ADD_VARINT };

                WriteVarint(instructions, (ulong)addData.Length);

                WriteVarint(body, (ulong)addData.Length);
                body.Add(0);
                WriteVarint(body, (ulong)addData.Length);
                WriteVarint(body, (ulong)instructions.Count);
                WriteVarint(body, 0);

                var checksum = Adler32(addData);

                if (index == corruptWindowIndex)
                    checksum ^= 1;

                body.Add((byte)(checksum >> 24));
                body.Add((byte)(checksum >> 16));
                body.Add((byte)(checksum >> 8));
                body.Add((byte)checksum);
                body.AddRange(addData);
                body.AddRange(instructions);

                stream.WriteByte(VCD_ADLER32);
            }

            WriteVarint(stream, (ulong)body.Count);
            stream.Write([.. body], 0, body.Count);
        }

        return stream.ToArray();
    }

    private static void WriteVarint
    (
        List<byte> target,
        ulong      value
    ) => target.AddRange(EncodeVarint(value));

    private static void WriteVarint
    (
        Stream target,
        ulong  value
    ) => target.Write(EncodeVarint(value));

    private static byte[] EncodeVarint
    (
        ulong value
    )
    {
        Span<byte> groups = stackalloc byte[10];
        var        count  = 0;

        do
        {
            groups[count++] =   (byte)(value & 0x7F);
            value           >>= 7;
        }
        while (value != 0);

        var result = new byte[count];

        for (var index = 0; index < count; index++)
        {
            var group = groups[count - 1 - index];

            if (index + 1 < count)
                group |= 0x80;

            result[index] = group;
        }

        return result;
    }

    private static uint Adler32
    (
        byte[] data
    )
    {
        const uint MODULUS = 65521;

        uint first  = 1;
        uint second = 0;

        foreach (var value in data)
        {
            first  = (first  + value) % MODULUS;
            second = (second + first) % MODULUS;
        }

        return (second << 16) | first;
    }

    private static byte[] CreateContent
    (
        int length
    )
    {
        var pattern = new byte[4096];
        var buffer  = new byte[length];

        for (var index = 0; index < pattern.Length; index++)
            pattern[index] = (byte)((index * 31) + 7);

        for (var offset = 0; offset < length; offset += pattern.Length)
        {
            var count = Math.Min(pattern.Length, length - offset);

            Buffer.BlockCopy(pattern, 0, buffer, offset, count);
        }

        return buffer;
    }

    private static byte[] ModifyWindow
    (
        byte[] source,
        int    index
    )
    {
        var window = new byte[WINDOW_SIZE];

        Buffer.BlockCopy(source, index * WINDOW_SIZE, window, 0, WINDOW_SIZE);

        for (var offset = 0; offset < window.Length; offset++)
            window[offset] ^= 0xFF;

        return window;
    }

    private static string LocateNativeLibrary()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        for (var depth = 0; depth < 8; depth++)
        {
            if (directory == null)
                break;

            var candidate = Path.Combine(directory.FullName, "XIVLauncher.XdeltaShim", "target", "release", "xivlauncher_xdelta_shim.dll");

            if (File.Exists(candidate))
                return candidate;

            candidate = Path.Combine(directory.FullName, "xivlauncher_xdelta_shim.dll");

            if (File.Exists(candidate))
                return candidate;

            directory = directory.Parent;
        }

        throw new FileNotFoundException("未找到 xivlauncher_xdelta_shim.dll, 请先构建 XIVLauncher.XdeltaShim");
    }

    private readonly record struct WindowPlan
    (
        byte[]? AddData,
        long    SourcePosition
    );

    private sealed class TempWorkspace : IDisposable
    {
        public TempWorkspace()
        {
            Root = Path.Combine(Path.GetTempPath(), "xivlauncher-vcdiff-tests", Guid.NewGuid().ToString("N"));

            Directory.CreateDirectory(Root);
        }

        public string Root { get; }

        public string PathOf
        (
            string name
        ) => Path.Combine(Root, name);

        public void Dispose()
        {
            try
            {
                Directory.Delete(Root, true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // ignored
            }
        }
    }
}
