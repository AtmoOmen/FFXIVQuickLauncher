using System.Text.Json.Serialization;
using XIVLauncher.Core.Constants;

namespace XIVLauncher.Application.News;

public class News
{
    private static readonly TimeSpan RECENT_WINDOW = TimeSpan.FromDays(3);

    [JsonPropertyName("PublishDate")]
    [JsonConverter(typeof(SdoDateTimeOffsetConverter))]
    public DateTimeOffset Date { get; set; }

    [JsonPropertyName("Title")]
    public string Title { get; set; } = null!;

    [JsonPropertyName("Summary")]
    public string Summary { get; set; } = null!;

    [JsonPropertyName("Id")]
    [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
    public int ID { get; set; }

    [JsonPropertyName("CategoryCode")]
    public int CategoryCode { get; set; }

    /// <summary>
    ///     官方排序权重, 大于 0 表示被人工置顶
    /// </summary>
    [JsonPropertyName("SortIndex")]
    public int SortIndex { get; set; }

    /// <summary>
    ///     站外跳转链接, 非空时不走站内文章详情
    /// </summary>
    [JsonPropertyName("OutLink")]
    public string? OutLink { get; set; }

    public string URL
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(OutLink))
                return OutLink;

            if (ID > 0)
                return Links.SDO_NEWS_ARTICLE_BASE_URL + ID;

            return string.Empty;
        }
    }

    /// <summary>
    ///     公告类 (维护 / 故障 / 热修 / 处罚)
    /// </summary>
    public bool IsAnnouncement =>
        CategoryCode is 8324 or 8325 or 8326 or 8327;

    /// <summary>
    ///     版本更新与停机维护公告
    /// </summary>
    public bool IsMaintenance =>
        CategoryCode == 8325;

    /// <summary>
    ///     故障与网络异常公告
    /// </summary>
    public bool IsIncident =>
        CategoryCode == 8326;

    /// <summary>
    ///     热修复完成公告
    /// </summary>
    public bool IsHotfix =>
        CategoryCode == 8327;

    /// <summary>
    ///     活动与商城资讯
    /// </summary>
    public bool IsEvent =>
        CategoryCode == 5311;

    public bool IsPinned =>
        SortIndex > 0;

    /// <summary>
    ///     是否为最近三天内发布的新动态
    /// </summary>
    public bool IsRecent
    {
        get
        {
            if (Date == default)
                return false;

            var age = DateTimeOffset.Now - Date;

            return age >= TimeSpan.Zero && age <= RECENT_WINDOW;
        }
    }
}
