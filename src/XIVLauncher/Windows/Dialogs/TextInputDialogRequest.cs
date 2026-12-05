using System.Windows;

namespace XIVLauncher.Windows.Dialogs;

internal sealed record TextInputDialogRequest
(
    string  Title,
    string  Message,
    string  InitialText,
    string? Placeholder,
    string  ConfirmText,
    string  CancelText,
    bool    AllowEmpty,
    Window? Owner
);
