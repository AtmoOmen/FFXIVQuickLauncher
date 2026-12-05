using System.Windows;

namespace XIVLauncher.Windows.Dialogs;

internal sealed record MessageDialogRequest
(
    string                            Title,
    string                            Message,
    string?                           Details,
    DialogTone                        Tone,
    IReadOnlyList<DialogButtonOption> Buttons,
    string?                           CancelResultID,
    DialogToolActions                 ToolActions,
    Window?                           Owner
);
