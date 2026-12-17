using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Serilog;
using XIVLauncher.Settings;
using XIVLauncher.Themes;

namespace XIVLauncher.Windows.ViewModel.Main;

internal sealed partial class AppearancePanelViewModel : ObservableObject
{
    private const string INVALID_COLOR_CODE_MESSAGE   = "请输入 6 位色值，如 #FF9800";
    private const string LOW_CONTRAST_WARNING_MESSAGE = "主题色与界面底色接近";

    private readonly ISettingsStore settingsStore;
    private          bool           isSyncing;
    private          bool           hasCustomDraft;
    private          string?        parsedCustomHex;

    public AppearancePanelViewModel
    (
        ISettingsStore settingsStore
    )
    {
        this.settingsStore = settingsStore;

        SyncFromSettings();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAppearanceSystem), nameof(IsAppearanceLight), nameof(IsAppearanceDark), nameof(HasLowContrastWarning), nameof(LowContrastWarningMessage), nameof(HasChanges), nameof(CanSave))]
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
    [NotifyPropertyChangedFor(nameof(IsAccentOrange), nameof(IsAccentBlue), nameof(IsAccentPurple), nameof(IsAccentCustom), nameof(HasColorCodeError), nameof(ColorCodeErrorMessage), nameof(HasLowContrastWarning), nameof(LowContrastWarningMessage), nameof(HasChanges), nameof(CanSave))]
    public partial ThemeAccent SelectedThemeAccent { get; set; } = ThemeAccent.Orange;

    partial void OnSelectedThemeAccentChanged
    (
        ThemeAccent value
    )
    {
        if (isSyncing)
            return;

        SaveErrorMessage = string.Empty;
        PreviewDraft();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLowContrastWarning), nameof(LowContrastWarningMessage), nameof(HasChanges), nameof(CanSave))]
    public partial Color CustomAccentColorValue { get; set; } = ThemeManager.DefaultCustomAccentColor;

    partial void OnCustomAccentColorValueChanged
    (
        Color value
    )
    {
        if (isSyncing)
            return;

        SaveErrorMessage = string.Empty;
        hasCustomDraft   = true;

        var hex = ThemeManager.FormatColorCode(value);
        parsedCustomHex = hex;
        PreviewCustomColor(value, hex, syncColor: false, syncText: true);
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasColorCodeError), nameof(ColorCodeErrorMessage), nameof(HasLowContrastWarning), nameof(LowContrastWarningMessage), nameof(HasChanges), nameof(CanSave))]
    public partial string CustomAccentHexText { get; set; } = ThemeManager.DefaultCustomAccentHex;

    partial void OnCustomAccentHexTextChanged
    (
        string value
    )
    {
        if (isSyncing)
            return;

        SaveErrorMessage = string.Empty;
        hasCustomDraft   = true;

        if (ThemeManager.TryParseColor(value, out var normalized, out var parsed, allowShort: true))
        {
            parsedCustomHex = normalized;
            PreviewCustomColor(parsed, normalized, syncColor: true, syncText: false);
            return;
        }

        parsedCustomHex = null;
        NotifyValidationAndSaveState();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSaveError))]
    public partial string SaveErrorMessage { get; set; } = string.Empty;

    public bool HasColorCodeError => SelectedThemeAccent == ThemeAccent.Custom && parsedCustomHex == null;

    public string ColorCodeErrorMessage => HasColorCodeError ?
                                               INVALID_COLOR_CODE_MESSAGE :
                                               string.Empty;

    public bool HasLowContrastWarning =>
        SelectedThemeAccent == ThemeAccent.Custom &&
        !HasColorCodeError                        &&
        ThemeManager.IsLowContrast(CustomAccentColorValue, SelectedAppearanceMode);

    public string LowContrastWarningMessage => HasLowContrastWarning ?
                                                   LOW_CONTRAST_WARNING_MESSAGE :
                                                   string.Empty;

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

            return parsedCustomHex == null ||
                   !string.Equals(parsedCustomHex, saved.CustomAccentColor, StringComparison.Ordinal);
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

    public void BeginEdit()
    {
        ThemeManager.ThemeChanged -= OnThemeChanged;
        ThemeManager.ThemeChanged += OnThemeChanged;
        SyncFromSettings();
    }

    public bool TrySave()
    {
        SaveErrorMessage = string.Empty;

        if (SelectedThemeAccent == ThemeAccent.Custom)
        {
            if (parsedCustomHex == null)
            {
                NotifyValidationAndSaveState();
                return false;
            }

            if (!string.Equals(CustomAccentHexText, parsedCustomHex, StringComparison.Ordinal))
            {
                isSyncing = true;
                try
                {
                    CustomAccentHexText = parsedCustomHex;
                }
                finally
                {
                    isSyncing = false;
                }
            }
        }

        var targetMode      = SelectedAppearanceMode;
        var targetAccent    = SelectedThemeAccent;
        var targetCustomHex = targetAccent == ThemeAccent.Custom ?
                                  parsedCustomHex :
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
            NotifyValidationAndSaveState();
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
        ThemeManager.ThemeChanged -= OnThemeChanged;
        SyncFromSettings();

        var saved = settingsStore.Settings.UI;
        ThemeManager.Apply(saved.AppearanceMode, saved.Accent, saved.CustomAccentColor);
    }

    private void OnThemeChanged
    (
        object?   sender,
        EventArgs e
    )
    {
        if (SelectedAppearanceMode != AppearanceMode.System || SelectedThemeAccent != ThemeAccent.Custom)
            return;

        OnPropertyChanged(nameof(HasLowContrastWarning));
        OnPropertyChanged(nameof(LowContrastWarningMessage));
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
                parsedCustomHex        = normalized;
                hasCustomDraft         = true;
            }
            else
            {
                CustomAccentColorValue = ThemeManager.DefaultCustomAccentColor;
                CustomAccentHexText    = ThemeManager.DefaultCustomAccentHex;
                parsedCustomHex        = ThemeManager.DefaultCustomAccentHex;
                hasCustomDraft         = false;
            }

            SaveErrorMessage = string.Empty;
        }
        finally
        {
            isSyncing = false;
        }

        NotifyValidationAndSaveState();
    }

    private void SelectCustomAccent()
    {
        if (!hasCustomDraft)
        {
            var initialColor = ThemeManager.CurrentAccentColor;
            var initialHex   = ThemeManager.FormatColorCode(initialColor);

            isSyncing = true;
            try
            {
                CustomAccentColorValue = initialColor;
                CustomAccentHexText    = initialHex;
                parsedCustomHex        = initialHex;
                hasCustomDraft         = true;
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
        }
        finally
        {
            isSyncing = false;
        }

        PreviewDraft();
        NotifyValidationAndSaveState();
    }

    private void NotifyValidationAndSaveState()
    {
        OnPropertyChanged(nameof(HasColorCodeError));
        OnPropertyChanged(nameof(ColorCodeErrorMessage));
        OnPropertyChanged(nameof(HasLowContrastWarning));
        OnPropertyChanged(nameof(LowContrastWarningMessage));
        OnPropertyChanged(nameof(HasChanges));
        OnPropertyChanged(nameof(CanSave));
    }

    private void PreviewDraft() =>
        ThemeManager.Apply(SelectedAppearanceMode, SelectedThemeAccent, GetPreviewCustomHex());

    private string? GetPreviewCustomHex() =>
        SelectedThemeAccent == ThemeAccent.Custom ?
            parsedCustomHex ?? ThemeManager.FormatColorCode(CustomAccentColorValue) :
            settingsStore.Settings.UI.CustomAccentColor;
}
