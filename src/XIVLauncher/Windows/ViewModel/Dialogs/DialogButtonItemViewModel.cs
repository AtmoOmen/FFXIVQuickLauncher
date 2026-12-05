using CommunityToolkit.Mvvm.Input;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using XIVLauncher.Windows.Dialogs;

namespace XIVLauncher.Windows.ViewModel.Dialogs;

internal sealed class DialogButtonItemViewModel
(
    string           id,
    string           text,
    DialogButtonRole role,
    bool             isDefault,
    bool             isCancel,
    Action<string>   select
)
    : ObservableObject
{
    public string ID { get; } = id;

    public string Text { get; } = text;

    public DialogButtonRole Role { get; } = role;

    public bool IsDefault { get; } = isDefault;

    public bool IsCancel { get; } = isCancel;

    public ICommand SelectCommand { get; } = new RelayCommand(() => select(id));
}
