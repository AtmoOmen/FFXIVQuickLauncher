namespace XIVLauncher.Windows.Dialogs;

internal sealed record DialogButtonOption
(
    string           ID,
    string           Text,
    DialogButtonRole Role,
    bool             IsDefault,
    bool             IsCancel
);
