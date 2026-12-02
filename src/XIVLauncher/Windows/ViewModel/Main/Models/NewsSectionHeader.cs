namespace XIVLauncher.Windows.ViewModel.Main.Models;

/// <summary>
///     新闻列表的分组标题行
/// </summary>
public sealed class NewsSectionHeader
{
    public required string Title { get; init; }

    public required string Subtitle { get; init; }

    public required bool IsAnnouncement { get; init; }

    public required bool IsFirst { get; init; }
}
