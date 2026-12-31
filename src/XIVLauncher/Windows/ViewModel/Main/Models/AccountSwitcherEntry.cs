using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using XIVLauncher.Accounts;
using XIVLauncher.Core;

namespace XIVLauncher.Windows.ViewModel.Main.Models;

internal class AccountSwitcherEntry
{
    public static AppPaths PathProvider { get; set; } = null!;

    public XIVAccount Account { get; set; } = null!;

    public ImageSource? ProfileImage { get; set; }

    public void UpdateProfileImage() =>
        ProfileImage = GetProfileImage(Account);

    public static ImageSource? GetProfileImage
    (
        XIVAccount account
    ) =>
        TryGetCustomProfileImagePath(account, out var imagePath) ?
            LoadProfileImage(imagePath) :
            null;

    public static ImageSource? LoadProfileImageFromPath
    (
        string imagePath
    ) =>
        LoadProfileImage(imagePath);

    public static void SaveCustomProfileImage
    (
        XIVAccount account,
        string     sourcePath
    )
    {
        var extension = Path.GetExtension(sourcePath);
        if (string.IsNullOrWhiteSpace(extension))
            throw new InvalidOperationException("所选头像文件缺少可识别的扩展名。");

        var imageBytes            = File.ReadAllBytes(sourcePath);
        var profileImageDirectory = GetProfileImageDirectory();
        Directory.CreateDirectory(profileImageDirectory);
        RemoveCustomProfileImage(account);

        var targetPath = Path.Combine(profileImageDirectory, $"{GetProfileImageFileKey(account)}{extension.ToLowerInvariant()}");
        File.WriteAllBytes(targetPath, imageBytes);
    }

    public static void RemoveCustomProfileImage
    (
        XIVAccount account
    )
    {
        foreach (var imagePath in EnumerateCustomProfileImagePaths(account))
            File.Delete(imagePath);
    }

    public static bool TryGetCustomProfileImagePath
    (
        XIVAccount account,
        out string imagePath
    )
    {
        imagePath = EnumerateCustomProfileImagePaths(account).FirstOrDefault() ?? string.Empty;
        return !string.IsNullOrWhiteSpace(imagePath);
    }

    private static BitmapFrame? LoadProfileImage
    (
        string imagePath
    )
    {
        using var stream  = File.OpenRead(imagePath);
        var       decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var       frame   = decoder.Frames.FirstOrDefault();
        if (frame == null)
            return null;

        frame.Freeze();
        return frame;
    }

    private static string[] EnumerateCustomProfileImagePaths
    (
        XIVAccount account
    )
    {
        var profileImageDirectory = GetProfileImageDirectory();
        return !Directory.Exists(profileImageDirectory) ?
                   [] :
                   Directory.GetFiles(profileImageDirectory, $"{GetProfileImageFileKey(account)}.*");

    }

    private static string GetProfileImageDirectory() =>
        Path.Combine(PathProvider.RoamingPath, "profilePictures", "custom");

    private static string GetProfileImageFileKey
    (
        XIVAccount account
    ) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(account.ID)));
}
