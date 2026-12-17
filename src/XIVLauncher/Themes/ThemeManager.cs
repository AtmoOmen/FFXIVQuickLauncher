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

    private static readonly PaletteHelper PaletteHelper = new();

    private static readonly Dictionary<(bool IsDark, ThemeAccent Accent), BitmapSource> LogoCache = [];

    private static ResourceDictionary? accentDictionary;
    private static Dispatcher?         uiDispatcher;
    private static bool                isSystemThemeSubscribed;
    private static volatile bool       isShuttingDown;
    private static bool                hasAppliedTheme;

    private static volatile AppearanceMode currentMode   = AppearanceMode.Dark;
    private static volatile bool           isDarkTheme   = true;
    private static volatile ThemeAccent    currentAccent = ThemeAccent.Orange;

    public static AppearanceMode CurrentMode => currentMode;

    public static bool IsDarkTheme => isDarkTheme;

    public static ThemeAccent CurrentAccent => currentAccent;

    public static Color CurrentAccentColor { get; private set; } = Color.FromRgb(0xFF, 0x98, 0x00);

    public static BitmapSource? CurrentLogo { get; private set; }

    public static event EventHandler? ThemeChanged;

    public static void Apply
    (
        AppearanceMode mode   = AppearanceMode.Dark,
        ThemeAccent    accent = ThemeAccent.Orange
    )
    {
        var isDark = ResolveIsDark(mode);

        if (hasAppliedTheme && currentMode == mode && isDarkTheme == isDark && currentAccent == accent)
            return;

        var primaryColor = ResolveAccentColor(isDark, accent);

        if (!isShuttingDown && WpfApplication.Current != null)
        {
            uiDispatcher ??= WpfApplication.Current.Dispatcher;

            if (!isSystemThemeSubscribed)
            {
                SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
                isSystemThemeSubscribed             = true;
            }

            ApplyBaseResourceDictionary(isDark);

            var theme = PaletteHelper.GetTheme();
            theme.SetBaseTheme(isDark ?
                                   BaseTheme.Dark :
                                   BaseTheme.Light);
            theme.SetPrimaryColor(primaryColor);
            theme.SetSecondaryColor(primaryColor);

            if (!isDark)
                theme.PrimaryMid = new ColorPair(primaryColor, Colors.White);

            PaletteHelper.SetTheme(theme);

            var logo = GetOrCreateLogo(isDark, accent, primaryColor);
            CurrentLogo = logo;

            ApplyAccentDictionary(isDark, primaryColor, logo);

            foreach (var window in WpfApplication.Current.Windows.OfType<ChromeWindow>())
                window.ApplyImmersiveDarkMode(isDark);
        }

        hasAppliedTheme    = true;
        currentMode        = mode;
        isDarkTheme        = isDark;
        currentAccent      = accent;
        CurrentAccentColor = primaryColor;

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
            var filePrefix    = $"launcher-{(isDark ? "dark" : "light")}-{accent.ToString().ToLowerInvariant()}";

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
                    Apply(currentMode, currentAccent);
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

    private static Color ResolveAccentColor
    (
        bool        isDark,
        ThemeAccent accent
    ) =>
        (isDark, accent) switch
        {
            (true, ThemeAccent.Orange)  => Color.FromRgb(0xFF, 0x98, 0x00),
            (false, ThemeAccent.Orange) => Color.FromRgb(0xB8, 0x3D, 0x0A),
            (true, ThemeAccent.Blue)    => Color.FromRgb(0x42, 0xA5, 0xF5),
            (false, ThemeAccent.Blue)   => Color.FromRgb(0x15, 0x65, 0xC0),
            (true, ThemeAccent.Purple)  => Color.FromRgb(0xBA, 0x68, 0xC8),
            (false, ThemeAccent.Purple) => Color.FromRgb(0x6D, 0x28, 0xD9),
            _                           => Color.FromRgb(0xFF, 0x98, 0x00)
        };

    private static BitmapSource GetOrCreateLogo
    (
        bool        isDark,
        ThemeAccent accent,
        Color       primaryColor
    )
    {
        if (LogoCache.TryGetValue((isDark, accent), out var cached))
            return cached;

        var generated = ThemeLogoGenerator.Generate(primaryColor, isDark);
        LogoCache[(isDark, accent)] = generated;

        return generated;
    }

    private static void ApplyAccentDictionary
    (
        bool         isDark,
        Color        primaryColor,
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
