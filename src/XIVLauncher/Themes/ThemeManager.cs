using System.Windows;
using System.Windows.Media;
using MaterialDesignThemes.Wpf;
using XIVLauncher.Xaml.Components;
using WpfApplication = System.Windows.Application;

namespace XIVLauncher.Themes;

public enum ThemeAccent
{
    Orange,
    Blue,
    Purple
}

public static class ThemeManager
{
    private static readonly PaletteHelper PaletteHelper = new();

    private static ResourceDictionary? accentDictionary;

    public static bool IsDarkTheme { get; private set; } = true;

    public static ThemeAccent CurrentAccent { get; private set; } = ThemeAccent.Orange;

    public static Color CurrentAccentColor { get; private set; } = Color.FromRgb(0xFF, 0x98, 0x00);

    public static event EventHandler? ThemeChanged;

    public static void Apply
    (
        bool        isDark = true,
        ThemeAccent accent = ThemeAccent.Orange
    )
    {
        var primaryColor = ResolveAccentColor(isDark, accent);

        IsDarkTheme        = isDark;
        CurrentAccent      = accent;
        CurrentAccentColor = primaryColor;

        if (WpfApplication.Current != null)
        {
            var theme = PaletteHelper.GetTheme();
            theme.SetBaseTheme(isDark ?
                                   BaseTheme.Dark :
                                   BaseTheme.Light);
            theme.SetPrimaryColor(primaryColor);
            theme.SetSecondaryColor(primaryColor);
            PaletteHelper.SetTheme(theme);

            ApplyAccentDictionary(isDark, primaryColor);

            foreach (var window in WpfApplication.Current.Windows.OfType<ChromeWindow>())
                window.ApplyImmersiveDarkMode(isDark);
        }

        ThemeChanged?.Invoke(null, EventArgs.Empty);
    }

    private static Color ResolveAccentColor
    (
        bool        isDark,
        ThemeAccent accent
    ) =>
        (isDark, accent) switch
        {
            (true, ThemeAccent.Orange)  => Color.FromRgb(0xFF, 0x98, 0x00),
            (false, ThemeAccent.Orange) => Color.FromRgb(0xC2, 0x41, 0x0C),
            (true, ThemeAccent.Blue)    => Color.FromRgb(0x42, 0xA5, 0xF5),
            (false, ThemeAccent.Blue)   => Color.FromRgb(0x15, 0x65, 0xC0),
            (true, ThemeAccent.Purple)  => Color.FromRgb(0xAB, 0x47, 0xBC),
            (false, ThemeAccent.Purple) => Color.FromRgb(0x6D, 0x28, 0xD9),
            _                           => Color.FromRgb(0xFF, 0x98, 0x00)
        };

    private static void ApplyAccentDictionary
    (
        bool  isDark,
        Color primaryColor
    )
    {
        var mergedDictionaries = WpfApplication.Current.Resources.MergedDictionaries;

        if (accentDictionary != null)
            mergedDictionaries.Remove(accentDictionary);

        var subtleAlpha = isDark ?
                              (byte)0x1E :
                              (byte)0x1A;
        var borderAlpha = isDark ?
                              (byte)0x70 :
                              (byte)0x66;

        var nextDictionary = new ResourceDictionary
        {
            ["App.Color.Accent.Primary"] = primaryColor,
            ["App.Brush.Accent.Subtle"]  = FreezeBrush(Color.FromArgb(subtleAlpha, primaryColor.R, primaryColor.G, primaryColor.B)),
            ["App.Brush.Accent.Border"]  = FreezeBrush(Color.FromArgb(borderAlpha, primaryColor.R, primaryColor.G, primaryColor.B))
        };

        mergedDictionaries.Add(nextDictionary);
        accentDictionary = nextDictionary;
    }

    private static SolidColorBrush FreezeBrush
    (
        Color color
    )
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();

        return brush;
    }
}
