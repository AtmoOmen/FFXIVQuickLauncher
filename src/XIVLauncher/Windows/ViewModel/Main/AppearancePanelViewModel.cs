using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Serilog;
using XIVLauncher.Settings;
using XIVLauncher.Themes;

namespace XIVLauncher.Windows.ViewModel.Main;

internal sealed partial class AppearancePanelViewModel : ObservableObject
{
    private const string INVALID_COLOR_CODE_MESSAGE = "请输入 6 位色值，如 #FF9800";

    private readonly ISettingsStore settingsStore;
    private          bool           isSyncing;

    public AppearancePanelViewModel
    (
        ISettingsStore settingsStore
    )
    {
        this.settingsStore = settingsStore;

        SyncFromSettings();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAppearanceSystem), nameof(IsAppearanceLight), nameof(IsAppearanceDark), nameof(HasChanges), nameof(CanSave))]
    public partial AppearanceMode SelectedAppearanceMode { get; set; } = AppearanceMode.Dark;

    partial void OnSelectedAppearanceModeChanged
    (
        AppearanceMode value
    )
    {
        if (isSyncing)
            return;

        SaveErrorMessage = string.Empty;
        PreviewDraft();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAccentOrange), nameof(IsAccentBlue), nameof(IsAccentPurple), nameof(IsAccentCustom), nameof(HasChanges), nameof(CanSave))]
    public partial ThemeAccent SelectedThemeAccent { get; set; } = ThemeAccent.Orange;

    partial void OnSelectedThemeAccentChanged
    (
        ThemeAccent value
    )
    {
        if (isSyncing)
            return;

        ColorCodeErrorMessage = string.Empty;
        SaveErrorMessage      = string.Empty;
        PreviewDraft();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasChanges), nameof(CanSave))]
    public partial Color CustomAccentColorValue { get; set; } = ThemeManager.DefaultCustomAccentColor;

    partial void OnCustomAccentColorValueChanged
    (
        Color value
    )
    {
        if (isSyncing)
            return;

        SaveErrorMessage = string.Empty;
        PreviewCustomColor(value, ThemeManager.FormatColorCode(value), syncColor: false, syncText: true);
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasChanges), nameof(CanSave))]
    public partial string CustomAccentHexText { get; set; } = ThemeManager.DefaultCustomAccentHex;

    partial void OnCustomAccentHexTextChanged
    (
        string value
    )
    {
        if (isSyncing)
            return;

        SaveErrorMessage = string.Empty;

        if (ThemeManager.TryParseColor(value, out var normalized, out var parsed, allowShort: false))
        {
            PreviewCustomColor(parsed, normalized, syncColor: true, syncText: false);
            return;
        }

        if (ThemeManager.TryParseColor(value, out _, out var shortParsed, allowShort: true))
        {
            PreviewCustomColor(shortParsed, string.Empty, syncColor: true, syncText: false);
            return;
        }

        ColorCodeErrorMessage = INVALID_COLOR_CODE_MESSAGE;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasColorCodeError), nameof(CanSave))]
    public partial string ColorCodeErrorMessage { get; set; } = string.Empty;

    public bool HasColorCodeError => !string.IsNullOrEmpty(ColorCodeErrorMessage);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSaveError))]
    public partial string SaveErrorMessage { get; set; } = string.Empty;

    public bool HasSaveError => !string.IsNullOrEmpty(SaveErrorMessage);

    public bool HasChanges
    {
        get
        {
            var saved = settingsStore.Settings.UI;
            if (SelectedAppearanceMode != saved.AppearanceMode || SelectedThemeAccent != saved.Accent)
                return true;

            if (SelectedThemeAccent != ThemeAccent.Custom)
                return false;

            return ThemeManager.TryParseColor(CustomAccentHexText, out var draftHex, out _, allowShort: true) ?
                       !string.Equals(draftHex, saved.CustomAccentColor, StringComparison.Ordinal) :
                       true;
        }
    }

    public bool CanSave => HasChanges && !HasColorCodeError;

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

    public void BeginEdit() =>
        SyncFromSettings();

    public bool TrySave()
    {
        SaveErrorMessage = string.Empty;

        if (SelectedThemeAccent == ThemeAccent.Custom)
        {
            if (!ThemeManager.TryParseColor(CustomAccentHexText, out var normalized, out var parsed, allowShort: true))
            {
                ColorCodeErrorMessage = INVALID_COLOR_CODE_MESSAGE;
                return false;
            }

            isSyncing = true;
            try
            {
                CustomAccentColorValue = parsed;
                CustomAccentHexText    = normalized;
                ColorCodeErrorMessage  = string.Empty;
            }
            finally
            {
                isSyncing = false;
            }
        }

        var targetMode      = SelectedAppearanceMode;
        var targetAccent    = SelectedThemeAccent;
        var targetCustomHex = targetAccent == ThemeAccent.Custom ?
                                  ThemeManager.FormatColorCode(CustomAccentColorValue) :
                                  settingsStore.Settings.UI.CustomAccentColor;

        try
        {
            settingsStore.Update
            (settings =>
                {
                    settings.UI.AppearanceMode = targetMode;
                    settings.UI.Accent         = targetAccent;

                    if (targetAccent == ThemeAccent.Custom && targetCustomHex != null)
                        settings.UI.CustomAccentColor = targetCustomHex;
                }
            );

            ThemeManager.Apply(targetMode, targetAccent, settingsStore.Settings.UI.CustomAccentColor);
            OnPropertyChanged(nameof(HasChanges));
            OnPropertyChanged(nameof(CanSave));
            return true;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "保存外观配置失败");
            SaveErrorMessage = $"保存失败：{ex.Message}";
            return false;
        }
    }

    public void DiscardAndRestore()
    {
        SyncFromSettings();

        var saved = settingsStore.Settings.UI;
        ThemeManager.Apply(saved.AppearanceMode, saved.Accent, saved.CustomAccentColor);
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
            SaveErrorMessage      = string.Empty;
        }
        finally
        {
            isSyncing = false;
        }

        OnPropertyChanged(nameof(HasChanges));
        OnPropertyChanged(nameof(CanSave));
    }

    private void SelectCustomAccent()
    {
        if (SelectedThemeAccent != ThemeAccent.Custom &&
            string.IsNullOrWhiteSpace(settingsStore.Settings.UI.CustomAccentColor) &&
            CustomAccentColorValue == ThemeManager.DefaultCustomAccentColor)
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

        PreviewDraft();
        OnPropertyChanged(nameof(HasChanges));
        OnPropertyChanged(nameof(CanSave));
    }

    private void PreviewDraft() =>
        ThemeManager.Apply(SelectedAppearanceMode, SelectedThemeAccent, GetPreviewCustomHex());

    private string? GetPreviewCustomHex() =>
        SelectedThemeAccent == ThemeAccent.Custom ?
            ThemeManager.FormatColorCode(CustomAccentColorValue) :
            settingsStore.Settings.UI.CustomAccentColor;
}
