using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Serilog;
using XIVLauncher.Settings;
using XIVLauncher.Themes;
using XIVLauncher.Windows.Services;

namespace XIVLauncher.Windows.ViewModel.Main;

internal sealed partial class AppearancePanelViewModel : ObservableObject
{
    private const string INVALID_COLOR_CODE_MESSAGE = "请输入 6 位色值，如 #FF9800";

    private readonly ISettingsStore settingsStore;
    private readonly IDialogService dialogService;
    private          bool           isSyncing;

    public AppearancePanelViewModel
    (
        ISettingsStore settingsStore,
        IDialogService dialogService
    )
    {
        this.settingsStore = settingsStore;
        this.dialogService = dialogService;

        SyncFromSettings();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAppearanceSystem), nameof(IsAppearanceLight), nameof(IsAppearanceDark))]
    public partial AppearanceMode SelectedAppearanceMode { get; set; } = AppearanceMode.Dark;

    partial void OnSelectedAppearanceModeChanged
    (
        AppearanceMode value
    )
    {
        if (isSyncing)
            return;

        SaveTheme(value, SelectedThemeAccent, GetEffectiveCustomHex());
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAccentOrange), nameof(IsAccentBlue), nameof(IsAccentPurple), nameof(IsAccentCustom))]
    public partial ThemeAccent SelectedThemeAccent { get; set; } = ThemeAccent.Orange;

    partial void OnSelectedThemeAccentChanged
    (
        ThemeAccent value
    )
    {
        if (isSyncing)
            return;

        ColorCodeErrorMessage = string.Empty;
        SaveTheme(SelectedAppearanceMode, value, GetEffectiveCustomHex());
    }

    [ObservableProperty]
    public partial Color CustomAccentColorValue { get; set; } = ThemeManager.DefaultCustomAccentColor;

    partial void OnCustomAccentColorValueChanged
    (
        Color value
    )
    {
        if (isSyncing)
            return;

        PreviewCustomColor(value, ThemeManager.FormatColorCode(value), syncColor: false, syncText: true);
    }

    [ObservableProperty]
    public partial string CustomAccentHexText { get; set; } = ThemeManager.DefaultCustomAccentHex;

    partial void OnCustomAccentHexTextChanged
    (
        string value
    )
    {
        if (isSyncing)
            return;

        if (ThemeManager.TryParseColor(value, out var normalized, out var parsed, allowShort: false))
        {
            PreviewCustomColor(parsed, normalized, syncColor: true, syncText: false);
            return;
        }

        ColorCodeErrorMessage = IsPotentiallyValidHexPrefix(value) ?
                                    string.Empty :
                                    INVALID_COLOR_CODE_MESSAGE;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasColorCodeError))]
    public partial string ColorCodeErrorMessage { get; set; } = string.Empty;

    public bool HasColorCodeError => !string.IsNullOrEmpty(ColorCodeErrorMessage);

    public bool IsAppearanceSystem
    {
        get => SelectedAppearanceMode == AppearanceMode.System;
        set
        {
            if (value)
                SelectedAppearanceMode = AppearanceMode.System;
        }
    }

    public bool IsAppearanceLight
    {
        get => SelectedAppearanceMode == AppearanceMode.Light;
        set
        {
            if (value)
                SelectedAppearanceMode = AppearanceMode.Light;
        }
    }

    public bool IsAppearanceDark
    {
        get => SelectedAppearanceMode == AppearanceMode.Dark;
        set
        {
            if (value)
                SelectedAppearanceMode = AppearanceMode.Dark;
        }
    }

    public bool IsAccentOrange
    {
        get => SelectedThemeAccent == ThemeAccent.Orange;
        set
        {
            if (value)
                SelectedThemeAccent = ThemeAccent.Orange;
        }
    }

    public bool IsAccentBlue
    {
        get => SelectedThemeAccent == ThemeAccent.Blue;
        set
        {
            if (value)
                SelectedThemeAccent = ThemeAccent.Blue;
        }
    }

    public bool IsAccentPurple
    {
        get => SelectedThemeAccent == ThemeAccent.Purple;
        set
        {
            if (value)
                SelectedThemeAccent = ThemeAccent.Purple;
        }
    }

    public bool IsAccentCustom
    {
        get => SelectedThemeAccent == ThemeAccent.Custom;
        set
        {
            if (value)
                SelectCustomAccent();
        }
    }

    public void CommitHexInput()
    {
        if (!ThemeManager.TryParseColor(CustomAccentHexText, out var normalized, out var parsed, allowShort: true))
        {
            ColorCodeErrorMessage = INVALID_COLOR_CODE_MESSAGE;
            return;
        }

        PreviewCustomColor(parsed, normalized, syncColor: true, syncText: true);
        CommitIfDirty();
    }

    public void CommitIfDirty()
    {
        var saved          = settingsStore.Settings.UI;
        var targetMode     = SelectedAppearanceMode;
        var targetAccent   = SelectedThemeAccent;
        var targetCustom   = targetAccent == ThemeAccent.Custom ?
                                 ThemeManager.FormatColorCode(CustomAccentColorValue) :
                                 saved.CustomAccentColor;

        var isSame = saved.AppearanceMode == targetMode &&
                     saved.Accent         == targetAccent &&
                     (targetAccent != ThemeAccent.Custom ||
                      string.Equals(saved.CustomAccentColor, targetCustom, StringComparison.Ordinal));

        if (isSame)
            return;

        SaveTheme(targetMode, targetAccent, targetCustom);
    }

    public void OnPopupClosed()
    {
        CommitIfDirty();

        if (!HasColorCodeError)
            return;

        isSyncing = true;
        try
        {
            CustomAccentHexText   = ThemeManager.FormatColorCode(CustomAccentColorValue);
            ColorCodeErrorMessage = string.Empty;
        }
        finally
        {
            isSyncing = false;
        }
    }

    private void SyncFromSettings()
    {
        var ui = settingsStore.Settings.UI;

        isSyncing = true;
        try
        {
            SelectedAppearanceMode = ui.AppearanceMode;
            SelectedThemeAccent    = ui.Accent;

            if (ThemeManager.TryParseColor(ui.CustomAccentColor, out var normalized, out var savedCustom))
            {
                CustomAccentColorValue = savedCustom;
                CustomAccentHexText    = normalized;
            }
            else
            {
                CustomAccentColorValue = ThemeManager.DefaultCustomAccentColor;
                CustomAccentHexText    = ThemeManager.DefaultCustomAccentHex;
            }

            ColorCodeErrorMessage = string.Empty;
        }
        finally
        {
            isSyncing = false;
        }
    }

    private void SelectCustomAccent()
    {
        if (string.IsNullOrWhiteSpace(settingsStore.Settings.UI.CustomAccentColor))
        {
            var initialColor = ThemeManager.CurrentAccentColor;
            isSyncing = true;
            try
            {
                CustomAccentColorValue = initialColor;
                CustomAccentHexText    = ThemeManager.FormatColorCode(initialColor);
            }
            finally
            {
                isSyncing = false;
            }
        }

        SelectedThemeAccent = ThemeAccent.Custom;
    }

    private void PreviewCustomColor
    (
        Color  color,
        string normalizedHex,
        bool   syncColor,
        bool   syncText
    )
    {
        isSyncing = true;
        try
        {
            if (syncColor)
                CustomAccentColorValue = color;

            if (syncText)
                CustomAccentHexText = normalizedHex;

            if (SelectedThemeAccent != ThemeAccent.Custom)
                SelectedThemeAccent = ThemeAccent.Custom;

            ColorCodeErrorMessage = string.Empty;
        }
        finally
        {
            isSyncing = false;
        }

        ThemeManager.Apply(SelectedAppearanceMode, ThemeAccent.Custom, normalizedHex);
    }

    private string? GetEffectiveCustomHex() =>
        SelectedThemeAccent == ThemeAccent.Custom ?
            ThemeManager.FormatColorCode(CustomAccentColorValue) :
            settingsStore.Settings.UI.CustomAccentColor;

    private void SaveTheme
    (
        AppearanceMode mode,
        ThemeAccent    accent,
        string?        customAccentColor
    )
    {
        ThemeManager.Apply(mode, accent, customAccentColor);

        try
        {
            settingsStore.Update
            (settings =>
                {
                    settings.UI.AppearanceMode = mode;
                    settings.UI.Accent         = accent;

                    if (accent == ThemeAccent.Custom &&
                        UISettings.TryNormalizeColorCode(customAccentColor, out var normalized))
                        settings.UI.CustomAccentColor = normalized;
                }
            );
        }
        catch (Exception ex)
        {
            Log.Error(ex, "保存外观配置失败");

            var saved = settingsStore.Settings.UI;
            SyncFromSettings();
            ThemeManager.Apply(saved.AppearanceMode, saved.Accent, saved.CustomAccentColor);

            _ = dialogService.ShowWarningAsync($"保存外观设置失败：{ex.Message}");
        }
    }

    private static bool IsPotentiallyValidHexPrefix
    (
        string? raw
    )
    {
        if (string.IsNullOrWhiteSpace(raw))
            return true;

        var span = raw.AsSpan().Trim();
        if (span.StartsWith("#"))
            span = span[1..];

        if (span.Length > 6)
            return false;

        foreach (var ch in span)
        {
            if (!char.IsAsciiHexDigit(ch))
                return false;
        }

        return true;
    }
}
