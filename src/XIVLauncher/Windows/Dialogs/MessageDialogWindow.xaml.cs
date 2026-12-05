using System.ComponentModel;
using System.Media;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Animation;
using XIVLauncher.Windows.ViewModel.Dialogs;

namespace XIVLauncher.Windows.Dialogs;

public partial class MessageDialogWindow
{
    private bool isClosing;
    private bool isClosed;

    private readonly MessageDialogViewModel viewModel;

    internal MessageDialogWindow
    (
        MessageDialogViewModel viewModel
    )
    {
        InitializeComponent();
        this.viewModel =  viewModel;
        DataContext    =  viewModel;
        Loaded         += OnLoaded;
        Closing        += OnClosing;
        Closed         += OnClosed;
    }

    private void OnLoaded
    (
        object          sender,
        RoutedEventArgs e
    )
    {
        switch (viewModel.Tone)
        {
            case DialogTone.Error:
                SystemSounds.Hand.Play();
                break;

            case DialogTone.Warning:
                SystemSounds.Exclamation.Play();
                break;
        }

        var defaultButton = ActionButtons.ItemContainerGenerator.ContainerFromItem
        (
            viewModel.Buttons.FirstOrDefault(button => button.IsDefault)
        );

        if (defaultButton is UIElement element)
            element.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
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
        viewModel.DisposeCopyFeedback();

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
