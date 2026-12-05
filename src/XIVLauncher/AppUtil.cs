using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows.Media.Imaging;
using XIVLauncher.Core.Utilities;
using XIVLauncher.GamePatch.Repair;
using XIVLauncher.Windows.Dialogs;
using XIVLauncher.Windows.Services;

namespace XIVLauncher;

public static class AppUtil
{
    extension(byte[] data)
    {
        public BitmapImage? ToBitmapImage()
        {
            if (data is not { Length: > 0 }) return null;

            var bitmapImage = new BitmapImage();

            using var stream = new MemoryStream(data);

            stream.Seek(0, SeekOrigin.Begin);
            bitmapImage.BeginInit();
            bitmapImage.CacheOption  = BitmapCacheOption.OnLoad;
            bitmapImage.StreamSource = stream;
            bitmapImage.EndInit();
            bitmapImage.Freeze();

            return bitmapImage;
        }
    }

    public static string? GetGitHash()
    {
        var asm   = typeof(AppUtil).Assembly;
        var attrs = asm.GetCustomAttributes<AssemblyMetadataAttribute>();
        return attrs.FirstOrDefault(a => a.Key == "GitHash")?.Value;
    }

    public static string? GetBuildOrigin()
    {
        var asm   = typeof(AppUtil).Assembly;
        var attrs = asm.GetCustomAttributes<AssemblyMetadataAttribute>();
        return attrs.FirstOrDefault(a => a.Key == "BuildOrigin")?.Value;
    }

    public static string? GetAssemblyVersion()
    {
        var assembly = Assembly.GetExecutingAssembly();
        var fvi      = FileVersionInfo.GetVersionInfo(assembly.Location);
        return fvi.FileVersion;
    }

    public static string GetFromResources(string resourceName)
    {
        var asm = typeof(AppUtil).Assembly;

        using var stream = asm.GetManifestResourceStream(resourceName);
        if (stream == null)
            return string.Empty;

        using var reader = new StreamReader(stream);

        return reader.ReadToEnd();
    }
}
