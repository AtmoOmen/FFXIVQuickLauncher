using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace XIVLauncher.Xaml.Components;

/// <summary>
///     Interaction logic for FolderEntry.xaml
/// </summary>
public partial class FolderEntry
{
    public static DependencyProperty TextProperty = DependencyProperty.Register
    (
        nameof(Text),
        typeof(string),
        typeof(FolderEntry),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault)
    );

    public static DependencyProperty DescriptionProperty = DependencyProperty.Register
    (
        nameof(Description),
        typeof(string),
        typeof(FolderEntry),
        new PropertyMetadata(null)
    );

    public string? Text
    {
        get => GetValue(TextProperty) as string;
        set => SetValue(TextProperty, value);
    }

    public string? Description
    {
        get => GetValue(DescriptionProperty) as string;
        set => SetValue(DescriptionProperty, value);
    }

    public FolderEntry() =>
        InitializeComponent();

    private void BrowseFolder(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title       = Description,
            Multiselect = false
        };

        if (dialog.ShowDialog(Window.GetWindow(this)) != true)
            return;

        Text = dialog.FolderName;

        GetBindingExpression(TextProperty)?.UpdateSource();
    }

    private void TextBoxBase_OnTextChanged(object sender, TextChangedEventArgs e) =>
        TextChanged?.Invoke(sender, e);

    public event TextChangedEventHandler? TextChanged;
}
