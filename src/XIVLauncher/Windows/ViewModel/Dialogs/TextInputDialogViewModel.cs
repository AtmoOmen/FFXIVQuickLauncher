using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using XIVLauncher.Windows.Dialogs;

namespace XIVLauncher.Windows.ViewModel.Dialogs;

internal sealed partial class TextInputDialogViewModel
(
    TextInputDialogRequest request,
    Action<bool>           complete
) : ObservableObject
{
    public string Title { get; } = request.Title;

    public string Message { get; } = request.Message;

    public string Placeholder { get; } = request.Placeholder ?? string.Empty;

    public string ConfirmText { get; } = request.ConfirmText;

    public string CancelText { get; } = request.CancelText;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    public partial string InputText { get; set; } = request.InitialText;

    public bool CanConfirm =>
        request.AllowEmpty || !string.IsNullOrWhiteSpace(InputText);

    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private void Confirm() =>
        complete(true);

    [RelayCommand]
    private void Cancel() =>
        complete(false);
}
