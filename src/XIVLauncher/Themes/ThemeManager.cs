using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MaterialDesignColors;
using MaterialDesignThemes.Wpf;
using Microsoft.Win32;
using Serilog;
using XIVLauncher.Settings;
using XIVLauncher.Xaml.Components;
using WpfApplication = System.Windows.Application;

namespace XIVLauncher.Themes;

public static class ThemeManager
{
    private const string PERSONALIZE_REGISTRY_PATH = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private const string APPS_USE_LIGHT_THEME_KEY  = "AppsUseLightTheme";
    private const string DARK_THEME_SUFFIX         = "Themes/Dark.xaml";
    private const string LIGHT_THEME_SUFFIX        = "Themes/Light.xaml";
    private const string OVERRIDES_SUFFIX          = "MaterialDesignOverrides.xaml";

    private static readonly Uri DARK_THEME_URI  = new("pack://application:,,,/XIVLauncherCN;component/Themes/Dark.xaml", UriKind.Absolute);
    private static readonly Uri LIGHT_THEME_URI = new("pack://application:,,,/XIVLauncherCN;component/Themes/Light.xaml", UriKind.Absolute);

    private const double LOW_CONTRAST_THRESHOLD = 2.0;

    private static readonly Color DarkBackgroundReference  = Color.FromRgb(0x30, 0x30, 0x30);
    private static readonly Color LightBackgroundReference = Color.FromRgb(0xFA, 0xFA, 0xFA);
    private static readonly Color DarkOnAccentForeground   = Color.FromRgb(0x1F, 0x1F, 0x1F);

    public static Color DefaultCustomAccentColor { get; } = Color.FromRgb(0x26, 0xA6, 0x9A);

    public static string DefaultCustomAccentHex { get; } = FormatColorCode(DefaultCustomAccentColor);

    private static readonly PaletteHelper PaletteHelper = new();

    private static readonly Dictionary<(bool IsDark, ThemeAccent Accent), BitmapSource> PresetLogoCache = [];

    private static (bool IsDark, Color Color, BitmapSource Bitmap)? lastCustomLogo;

    private static ResourceDictionary? accentDictionary;
    private static Dispatcher?         uiDispatcher;
    private static bool                isSystemThemeSubscribed;
    private static volatile bool       isShuttingDown;
    private static bool                hasAppliedTheme;

    private static volatile AppearanceMode currentMode              = AppearanceMode.Dark;
    private static volatile bool           isDarkTheme              = true;
    private static volatile ThemeAccent    currentAccent            = ThemeAccent.Orange;
    private static volatile string?        currentCustomAccentColor;

    public static AppearanceMode CurrentMode => currentMode;

    public static bool IsDarkTheme => isDarkTheme;

    public static ThemeAccent CurrentAccent => currentAccent;

    public static string? CurrentCustomAccentColor => currentCustomAccentColor;

    public static Color CurrentAccentColor { get; private set; } = Color.FromRgb(0xFF, 0x98, 0x00);

    public static BitmapSource? CurrentLogo { get; private set; }

    public static event EventHandler? ThemeChanged;

    public static void Apply
    (
        AppearanceMode mode              = AppearanceMode.Dark,
        ThemeAccent    accent            = ThemeAccent.Orange,
        string?        customAccentColor = null
    )
    {
        var hasCustomColor        = TryParseColor(customAccentColor, out var parsedHex, out var parsedCustomColor);
        var normalizedCustomColor = hasCustomColor ? parsedHex : null;
        var isDark                = ResolveIsDark(mode);
        var primaryColor          = ResolveAccentColor(isDark, accent, hasCustomColor ? parsedCustomColor : null);
        var customSwatchColor     = hasCustomColor ? parsedCustomColor : DefaultCustomAccentColor;

        if (hasAppliedTheme                                                                 &&
            currentMode  == mode                                                            &&
            isDarkTheme  == isDark                                                          &&
            currentAccent == accent                                                         &&
            CurrentAccentColor == primaryColor                                              &&
            string.Equals(currentCustomAccentColor, normalizedCustomColor, StringComparison.Ordinal))
            return;

        var isDarkModeChanged = !hasAppliedTheme || isDarkTheme != isDark;

        if (!isShuttingDown && WpfApplication.Current != null)
        {
            uiDispatcher ??= WpfApplication.Current.Dispatcher;

            if (!isSystemThemeSubscribed)
            {
                SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
                isSystemThemeSubscribed             = true;
            }

            if (isDarkModeChanged)
                ApplyBaseResourceDictionary(isDark);

            var theme = PaletteHelper.GetTheme();
            theme.SetBaseTheme(isDark ?
                                   BaseTheme.Dark :
                                   BaseTheme.Light);
            theme.SetPrimaryColor(primaryColor);
            theme.SetSecondaryColor(primaryColor);

            if (accent == ThemeAccent.Custom)
                theme.PrimaryMid = new ColorPair(primaryColor, GetContrastingForeground(primaryColor));
            else if (!isDark)
                theme.PrimaryMid = new ColorPair(primaryColor, Colors.White);

            PaletteHelper.SetTheme(theme);

            var logo = GetOrCreateLogo(isDark, accent, primaryColor);
            CurrentLogo = logo;

            ApplyAccentDictionary(isDark, primaryColor, customSwatchColor, logo);

            if (isDarkModeChanged)
            {
                foreach (var window in WpfApplication.Current.Windows.OfType<ChromeWindow>())
                    window.ApplyImmersiveDarkMode(isDark);
            }
        }

        hasAppliedTheme          = true;
        currentMode              = mode;
        isDarkTheme              = isDark;
        currentAccent            = accent;
        currentCustomAccentColor = normalizedCustomColor;
        CurrentAccentColor       = primaryColor;

        ThemeChanged?.Invoke(null, EventArgs.Empty);
    }

    public static void Shutdown()
    {
        isShuttingDown = true;

        if (!isSystemThemeSubscribed)
            return;

        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        isSystemThemeSubscribed             = false;
    }

    public static string ResolveShortcutIconPath
    (
        string roamingPath,
        string fallbackPath
    )
    {
        try
        {
            var isDark        = isDarkTheme;
            var accent        = currentAccent;
            var primaryColor  = CurrentAccentColor;
            var logo          = CurrentLogo ?? GetOrCreateLogo(isDark, accent, primaryColor);
            var iconDirectory = Path.Combine(roamingPath, "themeIcons");
            var modeSegment   = isDark ? "dark" : "light";
            var accentSegment = accent == ThemeAccent.Custom ?
                                    $"custom-{primaryColor.R:x2}{primaryColor.G:x2}{primaryColor.B:x2}" :
                                    accent.ToString().ToLowerInvariant();
            var filePrefix = $"launcher-{modeSegment}-{accentSegment}";

            return IconFileHelper.SaveIconFile(logo, iconDirectory, filePrefix, cleanupOldFiles: false);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "导出主题快捷方式图标失败，回退至启动器默认图标");
            return fallbackPath;
        }
    }

    private static bool ResolveIsDark
    (
        AppearanceMode mode
    ) =>
        mode switch
        {
            AppearanceMode.Dark   => true,
            AppearanceMode.Light  => false,
            AppearanceMode.System => ReadSystemIsDark(),
            _                     => true
        };

    private static bool ReadSystemIsDark()
    {
        try
        {
            using var key   = Registry.CurrentUser.OpenSubKey(PERSONALIZE_REGISTRY_PATH);
            var       value = key?.GetValue(APPS_USE_LIGHT_THEME_KEY);

            return value is int intValue ?
                       intValue == 0 :
                       true;
        }
        catch
        {
            return true;
        }
    }

    private static void OnUserPreferenceChanged
    (
        object?                        sender,
        UserPreferenceChangedEventArgs e
    )
    {
        if (isShuttingDown || e.Category != UserPreferenceCategory.General || currentMode != AppearanceMode.System)
            return;

        var dispatcher = uiDispatcher;
        if (dispatcher is not { HasShutdownStarted: false, HasShutdownFinished: false })
            return;

        dispatcher.BeginInvoke
        (() =>
            {
                if (isShuttingDown || dispatcher.HasShutdownStarted || currentMode != AppearanceMode.System)
                    return;

                var nextIsDark = ResolveIsDark(AppearanceMode.System);

                if (nextIsDark != isDarkTheme)
                    Apply(currentMode, currentAccent, currentCustomAccentColor);
            }
        );
    }

    private static void ApplyBaseResourceDictionary
    (
        bool isDark
    )
    {
        var mergedDictionaries = WpfApplication.Current.Resources.MergedDictionaries;
        var targetURI          = isDark ? DARK_THEME_URI : LIGHT_THEME_URI;
        var targetSuffix       = isDark ? DARK_THEME_SUFFIX : LIGHT_THEME_SUFFIX;

        var themeIndex = -1;

        for (var i = 0; i < mergedDictionaries.Count; i++)
        {
            var source = mergedDictionaries[i].Source?.OriginalString;

            if (source == null)
                continue;

            if (source.EndsWith(DARK_THEME_SUFFIX, StringComparison.OrdinalIgnoreCase) ||
                source.EndsWith(LIGHT_THEME_SUFFIX, StringComparison.OrdinalIgnoreCase))
            {
                themeIndex = i;

                break;
            }
        }

        if (themeIndex >= 0)
        {
            var existingSource = mergedDictionaries[themeIndex].Source?.OriginalString;

            if (existingSource != null && existingSource.EndsWith(targetSuffix, StringComparison.OrdinalIgnoreCase))
                return;

            mergedDictionaries[themeIndex] = new ResourceDictionary { Source = targetURI };

            return;
        }

        var overridesIndex = -1;

        for (var i = 0; i < mergedDictionaries.Count; i++)
        {
            var source = mergedDictionaries[i].Source?.OriginalString;

            if (source != null && source.EndsWith(OVERRIDES_SUFFIX, StringComparison.OrdinalIgnoreCase))
            {
                overridesIndex = i;

                break;
            }
        }

        var newDictionary = new ResourceDictionary { Source = targetURI };

        if (overridesIndex >= 0)
            mergedDictionaries.Insert(overridesIndex, newDictionary);
        else
            mergedDictionaries.Add(newDictionary);
    }

    public static bool TryParseColor
    (
        string?    colorCode,
        out string normalizedColorCode,
        out Color  color,
        bool       allowShort = true
    )
    {
        color = default;

        if (!UISettings.TryNormalizeColorCode(colorCode, out normalizedColorCode, allowShort))
            return false;

        var bytes = Convert.FromHexString(normalizedColorCode.AsSpan(1));
        color = Color.FromRgb(bytes[0], bytes[1], bytes[2]);
        return true;
    }

    public static string FormatColorCode
    (
        Color color
    ) =>
        $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    public static bool IsLowContrast
    (
        Color          accentColor,
        AppearanceMode mode
    )
    {
        var background = ResolveIsDark(mode) ?
                             DarkBackgroundReference :
                             LightBackgroundReference;
        return GetContrastRatio(accentColor, background) < LOW_CONTRAST_THRESHOLD;
    }

    private static Color ResolveAccentColor
    (
        bool        isDark,
        ThemeAccent accent,
        Color?      customColor = null
    )
    {
        if (accent == ThemeAccent.Custom && customColor.HasValue)
            return customColor.Value;

        return (isDark, accent) switch
        {
            (true, ThemeAccent.Orange)  => Color.FromRgb(0xFF, 0x98, 0x00),
            (false, ThemeAccent.Orange) => Color.FromRgb(0xB8, 0x3D, 0x0A),
            (true, ThemeAccent.Blue)    => Color.FromRgb(0x42, 0xA5, 0xF5),
            (false, ThemeAccent.Blue)   => Color.FromRgb(0x15, 0x65, 0xC0),
            (true, ThemeAccent.Purple)  => Color.FromRgb(0xBA, 0x68, 0xC8),
            (false, ThemeAccent.Purple) => Color.FromRgb(0x6D, 0x28, 0xD9),
            _                           => Color.FromRgb(0xFF, 0x98, 0x00)
        };
    }

    private static Color GetContrastingForeground
    (
        Color background
    )
    {
        var darkRatio  = GetContrastRatio(background, DarkOnAccentForeground);
        var whiteRatio = GetContrastRatio(background, Colors.White);

        if (darkRatio < 4.5 && whiteRatio < 4.5)
            return Colors.Black;

        return darkRatio >= whiteRatio ?
                   DarkOnAccentForeground :
                   Colors.White;
    }

    private static double GetContrastRatio
    (
        Color first,
        Color second
    )
    {
        var l1 = GetRelativeLuminance(first);
        var l2 = GetRelativeLuminance(second);
        return (Math.Max(l1, l2) + 0.05) / (Math.Min(l1, l2) + 0.05);
    }

    private static double GetRelativeLuminance
    (
        Color color
    )
    {
        var r = LinearizeChannel(color.R);
        var g = LinearizeChannel(color.G);
        var b = LinearizeChannel(color.B);

        return (0.2126 * r) + (0.7152 * g) + (0.0722 * b);

        static double LinearizeChannel(byte channel)
        {
            var srgb = channel / 255.0;
            return srgb <= 0.03928 ?
                       srgb / 12.92 :
                       Math.Pow((srgb + 0.055) / 1.055, 2.4);
        }
    }

    private static BitmapSource GetOrCreateLogo
    (
        bool        isDark,
        ThemeAccent accent,
        Color       primaryColor
    )
    {
        if (accent == ThemeAccent.Custom)
        {
            if (lastCustomLogo is { } cached && cached.IsDark == isDark && cached.Color == primaryColor)
                return cached.Bitmap;

            var customLogo = ThemeLogoGenerator.Generate(primaryColor, isDark);
            lastCustomLogo = (isDark, primaryColor, customLogo);
            return customLogo;
        }

        if (PresetLogoCache.TryGetValue((isDark, accent), out var presetCached))
            return presetCached;

        var generated = ThemeLogoGenerator.Generate(primaryColor, isDark);
        PresetLogoCache[(isDark, accent)] = generated;

        return generated;
    }

    private static void ApplyAccentDictionary
    (
        bool         isDark,
        Color        primaryColor,
        Color        customSwatchColor,
        BitmapSource logo
    )
    {
        var mergedDictionaries = WpfApplication.Current.Resources.MergedDictionaries;

        if (accentDictionary != null)
            mergedDictionaries.Remove(accentDictionary);

        var subtleAlpha = isDark ?
                              (byte)0x1E :
                              (byte)0x16;
        var borderAlpha = isDark ?
                              (byte)0x70 :
                              (byte)0x66;

        var nextDictionary = new ResourceDictionary
        {
            ["App.Brush.Accent.Subtle"]       = FreezeBrush(Color.FromArgb(subtleAlpha, primaryColor.R, primaryColor.G, primaryColor.B)),
            ["App.Brush.Accent.Border"]       = FreezeBrush(Color.FromArgb(borderAlpha, primaryColor.R, primaryColor.G, primaryColor.B)),
            ["App.Brush.AccentSwatch.Orange"] = FreezeBrush(ResolveAccentColor(isDark, ThemeAccent.Orange)),
            ["App.Brush.AccentSwatch.Blue"]   = FreezeBrush(ResolveAccentColor(isDark, ThemeAccent.Blue)),
            ["App.Brush.AccentSwatch.Purple"] = FreezeBrush(ResolveAccentColor(isDark, ThemeAccent.Purple)),
            ["App.Brush.AccentSwatch.Custom"] = FreezeBrush(customSwatchColor),
            ["App.Image.Logo"]                = logo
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
