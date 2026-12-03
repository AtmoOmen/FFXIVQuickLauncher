using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Media;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Documents;
using MdXaml;
using XIVLauncher.Core;
using XIVLauncher.Core.Constants;
using XIVLauncher.Windows.ViewModel;
using XIVLauncher.Xaml.Components;

namespace XIVLauncher.Windows;

/// <summary>
///     更新日志窗口。
/// </summary>
public partial class ChangelogWindow
{
    private ChangeLogWindowViewModel Model => (ChangeLogWindowViewModel)DataContext;

    public ChangelogWindow(AppPaths appPaths)
    {
        InitializeComponent();

        DiscordButton.Click += (_, _) => Process.Start(new ProcessStartInfo(Links.DISCORD_URL) { UseShellExecute = true });
        DataContext         =  new ChangeLogWindowViewModel();
        Model.ChangeLogText =  File.ReadAllText(Path.Combine(appPaths.ResourcesPath, "CHANGELOG.txt"));
        DependencyPropertyDescriptor.FromProperty(MarkdownScrollViewer.MarkdownProperty, typeof(MarkdownScrollViewer))
                                    ?.AddValueChanged(ChangeLogText, (_, _) => RestyleListMarkers());

        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    private void RestyleListMarkers() =>
        Dispatcher.BeginInvoke
        (() =>
            {
                if (ChangeLogText.Document is not { } document)
                    return;

                var lists      = new List<List>();
                var paragraphs = new List<Paragraph>();
                CollectListsAndParagraphs(document.Blocks, lists, paragraphs);

                foreach (var list in lists)
                    list.MarkerStyle = TextMarkerStyle.None;

                foreach (var paragraph in paragraphs)
                {
                    if (paragraph.Inlines.FirstInline is Run { Text: { } text } run && !text.StartsWith("•", StringComparison.Ordinal))
                    {
                        paragraph.Inlines.InsertBefore(run, new Run("•\u2002"));
                        paragraph.Padding    = new Thickness(21, 0, 0, 0);
                        paragraph.TextIndent = -21;
                    }
                }
            }
        );

    private static void CollectListsAndParagraphs(BlockCollection blocks, List<List> lists, List<Paragraph> paragraphs)
    {
        foreach (var block in blocks)
        {
            switch (block)
            {
                case List list:
                    lists.Add(list);
                    foreach (var item in list.ListItems)
                        CollectListsAndParagraphs(item.Blocks, lists, paragraphs);
                    break;
                case Paragraph paragraph:
                    paragraphs.Add(paragraph);
                    break;
            }
        }
    }

    public void UpdateVersion(string version)
    {
        Model.UpdateNotice = "XIVLauncherCN (Soil) 已更新至新版本";
        Model.VersionText  = $"v{version}";
    }

    public new void Show()
    {
        PlayOpenSound();
        base.Show();
    }

    public new bool? ShowDialog()
    {
        PlayOpenSound();
        return base.ShowDialog();
    }

    private static void PlayOpenSound() =>
        SystemSounds.Asterisk.Play();

    private void CloseButton_Click(object sender, RoutedEventArgs e) =>
        Close();

    public class VersionMeta
    {
        [JsonPropertyName("version")]
        public string Version { get; set; } = string.Empty;

        [JsonPropertyName("url")]
        public string Url { get; set; } = string.Empty;

        [JsonPropertyName("changelog")]
        public string Changelog { get; set; } = string.Empty;

        [JsonPropertyName("when")]
        public DateTime When { get; set; }
    }

    public class ReleaseMeta
    {
        [JsonPropertyName("releaseVersion")]
        public VersionMeta ReleaseVersion { get; set; } = new();

        [JsonPropertyName("prereleaseVersion")]
        public VersionMeta PrereleaseVersion { get; set; } = new();
    }
}
