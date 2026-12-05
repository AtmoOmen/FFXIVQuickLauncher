namespace XIVLauncher.Windows.Dialogs;

internal sealed record DialogButton<TResult>
(
    TResult          Result,
    string           Text,
    DialogButtonRole Role      = DialogButtonRole.Secondary,
    bool             IsDefault = false,
    bool             IsCancel  = false
);
