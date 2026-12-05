using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Animation;
using XIVLauncher.Windows.ViewModel.Dialogs;

namespace XIVLauncher.Windows.Dialogs;

public partial class TextInputDialogWindow
{
    private bool isClosing;
    private bool isClosed;

    internal TextInputDialogWindow
    (
        TextInputDialogViewModel viewModel
    )
    {
        InitializeComponent();
        DataContext =  viewModel;
        Loaded      += OnLoaded;
        Closing     += OnClosing;
        Closed      += OnClosed;
    }

    private void OnLoaded
    (
        object          sender,
        RoutedEventArgs e
    )
    {
        InputBox.Focus();
        InputBox.SelectAll();
    }

    private void OnClosed
    (
        object?   sender,
        EventArgs e
    ) =>
        isClosed = true;

    private void Header_OnMouseLeftButtonDown
    (
        object               sender,
        MouseButtonEventArgs e
    )
    {
        if (e.ButtonState == MouseButtonState.Pressed)
            DragMove();
    }

    private void OnClosing
    (
        object?         sender,
        CancelEventArgs e
    )
    {
        if (isClosing)
            return;

        if (TryFindResource("WindowCloseAnimation") is not Storyboard storyboard)
            return;

        e.Cancel         = true;
        isClosing        = true;
        IsHitTestVisible = false;

        var closeStoryboard = storyboard.Clone();
        closeStoryboard.Completed += OnCloseAnimationCompleted;
        closeStoryboard.Begin(this);
    }

    private void OnCloseAnimationCompleted
    (
        object?   sender,
        EventArgs e
    )
    {
        if (!isClosed)
            Close();
    }
}
