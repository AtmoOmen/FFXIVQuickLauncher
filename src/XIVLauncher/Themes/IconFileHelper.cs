using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace XIVLauncher.Themes;

internal static class IconFileHelper
{
    private const int MAX_ICON_SIZE   = 256;
    private const int ICO_HEADER_SIZE = 22;

    public static string SaveIconFile
    (
        BitmapSource bitmapSource,
        string       iconDirectory,
        string       filePrefix,
        bool         cleanupOldFiles = false
    )
    {
        Directory.CreateDirectory(iconDirectory);

        var normalized = NormalizeIconBitmap(bitmapSource);
        var dimension  = normalized.PixelWidth;

        byte[] pngBytes;

        using (var pngStream = new MemoryStream())
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(normalized));
            encoder.Save(pngStream);
            pngBytes = pngStream.ToArray();
        }

        var contentHash = Convert.ToHexString(SHA256.HashData(pngBytes))[..8];
        var iconPath    = Path.Combine(iconDirectory, $"{filePrefix}-{contentHash}.ico");

        if (cleanupOldFiles)
        {
            foreach (var existingFile in Directory.GetFiles(iconDirectory, $"{filePrefix}*.ico"))
            {
                if (string.Equals(existingFile, iconPath, StringComparison.OrdinalIgnoreCase))
                    continue;

                try
                {
                    File.Delete(existingFile);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // ignored
                }
            }
        }

        if (File.Exists(iconPath))
            return iconPath;

        var sizeByte = dimension >= MAX_ICON_SIZE ? (byte)0 : (byte)dimension;
        var header   = new byte[ICO_HEADER_SIZE];
        header[2]  = 1;
        header[4]  = 1;
        header[6]  = sizeByte;
        header[7]  = sizeByte;
        header[10] = 1;
        header[12] = 32;
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(14, 4), checked((uint)pngBytes.Length));
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(18, 4), ICO_HEADER_SIZE);

        var tempPath = $"{iconPath}.{Guid.NewGuid():N}.tmp";

        try
        {
            using (var stream = File.Create(tempPath))
            {
                stream.Write(header);
                stream.Write(pngBytes);
            }

            File.Move(tempPath, iconPath, overwrite: true);
        }
        catch
        {
            try
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // ignored
            }

            throw;
        }

        return iconPath;
    }

    private static BitmapSource NormalizeIconBitmap
    (
        BitmapSource bitmapSource
    )
    {
        var          width  = bitmapSource.PixelWidth;
        var          height = bitmapSource.PixelHeight;
        var          side   = Math.Min(width, height);
        BitmapSource square = bitmapSource;

        if (width != height)
        {
            var cropRect = new Int32Rect((width - side) / 2, (height - side) / 2, side, side);
            square = new CroppedBitmap(bitmapSource, cropRect);
            square.Freeze();
        }

        if (side <= MAX_ICON_SIZE)
            return square;

        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);

        using (var context = visual.RenderOpen())
            context.DrawImage(square, new Rect(0, 0, MAX_ICON_SIZE, MAX_ICON_SIZE));

        var resized = new RenderTargetBitmap(MAX_ICON_SIZE, MAX_ICON_SIZE, 96, 96, PixelFormats.Pbgra32);
        resized.Render(visual);
        resized.Freeze();
        return resized;
    }
}
