using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WpfApplication = System.Windows.Application;

namespace XIVLauncher.Themes;

internal static class ThemeLogoGenerator
{
    private const string LOGO_TEMPLATE_URI = "pack://application:,,,/XIVLauncherCN;component/Resources/logo.png";

    private static readonly Lock TemplateLock = new();

    private static byte[]? templatePixels;
    private static int     templateWidth;
    private static int     templateHeight;

    public static BitmapSource Generate
    (
        Color primaryColor,
        bool  isDark
    )
    {
        EnsureTemplateLoaded();

        var source       = templatePixels!;
        var width        = templateWidth;
        var height       = templateHeight;
        var stride       = width * 4;
        var output       = new byte[source.Length];
        var highlightMix = isDark ?
                               0.35 :
                               0.25;

        Span<byte> bLut = stackalloc byte[256];
        Span<byte> gLut = stackalloc byte[256];
        Span<byte> rLut = stackalloc byte[256];

        for (var v = 0; v < 256; v++)
        {
            var highlight = Math.Clamp((v - 128) / 127.0, 0.0, 1.0);
            var mix       = highlight * highlightMix;
            bLut[v]       = (byte)Math.Round(primaryColor.B + ((255 - primaryColor.B) * mix));
            gLut[v]       = (byte)Math.Round(primaryColor.G + ((255 - primaryColor.G) * mix));
            rLut[v]       = (byte)Math.Round(primaryColor.R + ((255 - primaryColor.R) * mix));
        }

        for (var i = 0; i < source.Length; i += 4)
        {
            var alpha = source[i + 3];
            if (alpha == 0)
                continue;

            var value = source[i];
            output[i]     = bLut[value];
            output[i + 1] = gLut[value];
            output[i + 2] = rLut[value];
            output[i + 3] = alpha;
        }

        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, output, stride);
        bitmap.Freeze();

        return bitmap;
    }

    private static void EnsureTemplateLoaded()
    {
        if (templatePixels != null)
            return;

        lock (TemplateLock)
        {
            if (templatePixels != null)
                return;

            var resourceInfo = WpfApplication.GetResourceStream(new Uri(LOGO_TEMPLATE_URI, UriKind.Absolute)) ??
                               throw new InvalidOperationException("无法加载图标模板资源");

            using var stream  = resourceInfo.Stream;
            var       decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            var       frame   = decoder.Frames[0];

            BitmapSource bgraSource = frame.Format == PixelFormats.Bgra32 ?
                                          frame :
                                          new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);

            var width  = bgraSource.PixelWidth;
            var height = bgraSource.PixelHeight;
            var stride = width * 4;
            var pixels = new byte[height * stride];
            bgraSource.CopyPixels(pixels, stride, 0);

            templateWidth  = width;
            templateHeight = height;
            templatePixels = pixels;
        }
    }
}
