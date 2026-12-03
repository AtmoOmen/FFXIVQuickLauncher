using System.Windows;
using Microsoft.Win32;

namespace XIVLauncher.Xaml.Components;

/// <summary>
///     Interaction logic for FolderEntry.xaml
/// </summary>
public partial class FileEntry
{
    public static DependencyProperty TextProperty = DependencyProperty.Register
    (
        nameof(Text),
        typeof(string),
        typeof(FileEntry),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault)
    );

    public static DependencyProperty DescriptionProperty = DependencyProperty.Register
    (
        nameof(Description),
        typeof(string),
        typeof(FileEntry),
        new PropertyMetadata(null)
    );

    public static DependencyProperty FiltersProperty = DependencyProperty.Register
    (
        nameof(Filters),
        typeof(string),
        typeof(FileEntry),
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

    public string Filters
    {
        get => GetValue(FiltersProperty) as string ?? string.Empty;
        set => SetValue(FiltersProperty, value);
    }

    public FileEntry() =>
        InitializeComponent();

    private void BrowseFolder(object sender, RoutedEventArgs e)
    {
        var filterSets = Filters.Split(';');
        var filters    = new List<string>(filterSets.Length);

        foreach (var filterSet in filterSets)
        {
            var filterOptions = filterSet.Split(',');
            filters.Add($"{filterOptions[0].Trim()}|{filterOptions[1].Trim()}");
        }

        var dialog = new OpenFileDialog
        {
            Title           = Description,
            CheckFileExists = true,
            Filter          = string.Join("|", filters)
        };

        if (dialog.ShowDialog(Window.GetWindow(this)) != true)
            return;

        Text = dialog.FileName;

        GetBindingExpression(TextProperty)?.UpdateSource();
    }
}
