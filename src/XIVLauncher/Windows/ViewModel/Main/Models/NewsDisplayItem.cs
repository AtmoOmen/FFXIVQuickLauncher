using System.Globalization;
using XIVLauncher.Common.Http.Site;

namespace XIVLauncher.Windows.ViewModel.Main.Models;

/// <summary>
///     新闻列表行的展示模型, 将官方字段映射为视觉语义
/// </summary>
public sealed class NewsDisplayItem
{
    public NewsDisplayItem
    (
        News news
    )
    {
        Source     = news;
        Title      = news.Title;
        DateText   = news.Date == default ? string.Empty : news.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        Summary    = news.Summary?.Trim() ?? string.Empty;
        HasSummary = Summary.Length > 0;

        (BadgeKind, BadgeText) = news switch
        {
            { IsMaintenance: true } => (NewsBadgeKind.Maintenance, "维护"),
            { IsIncident: true }    => (NewsBadgeKind.Incident, "故障"),
            { IsHotfix: true }      => (NewsBadgeKind.Hotfix, "热修"),
            { IsEvent: true }       => (NewsBadgeKind.Event, "活动"),
            _                       => (NewsBadgeKind.None, string.Empty)
        };

        IsHighlighted       = news.IsAnnouncement && news.IsPinned;
        IsPinnedMaintenance = news.IsMaintenance && news.IsPinned;
        IsRecent            = news.IsRecent;
    }

    public News Source { get; }

    public string Title { get; }

    public string DateText { get; }

    public string Summary { get; }

    public bool HasSummary { get; }

    public NewsBadgeKind BadgeKind { get; }

    public string BadgeText { get; }

    public bool HasBadge => BadgeKind != NewsBadgeKind.None;

    /// <summary>
    ///     人工置顶的公告, 日期使用强调色
    /// </summary>
    public bool IsHighlighted { get; }

    /// <summary>
    ///     人工置顶的维护公告, 整行加重并显示左侧强调条
    /// </summary>
    public bool IsPinnedMaintenance { get; }

    public bool IsRecent { get; }
}
