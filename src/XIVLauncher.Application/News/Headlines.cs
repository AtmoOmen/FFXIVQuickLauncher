using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Serilog;
using XIVLauncher.Core.Constants;
using XIVLauncher.Game;

namespace XIVLauncher.Application.News;

/// <summary>
///     官网公告、资讯与轮播数据.
/// </summary>
public class Headlines
{
    private const int NEWS_HTTP_ATTEMPTS = 3;

    private const string HIDDEN_SUMMARY = "333";

    private static readonly TimeSpan NEWS_HTTP_RETRY_DELAY = TimeSpan.FromSeconds(2);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    /// <summary>
    ///     公告, 官方按置顶权重与发布时间排序
    /// </summary>
    [JsonPropertyName("news")]
    public News[] News { get; set; } = [];

    /// <summary>
    ///     资讯, 官方按置顶权重与发布时间排序
    /// </summary>
    [JsonPropertyName("topics")]
    public News[] Topics { get; set; } = [];

    [JsonPropertyName("banner")]
    public Banner[] Banner { get; set; } = [];

    public static async Task<Headlines> GetHeadlinesAsync
    (
        IGameLauncher game
    )
    {
        var bannersTask       = GetBannersSafeAsync(game);
        var announcementsTask = GetCategoryNewsAsync(game, Links.SDO_NEWS_ANNOUNCEMENT_API_URL);
        var topicsTask        = GetCategoryNewsAsync(game, Links.SDO_NEWS_TOPICS_API_URL);

        await Task.WhenAll(bannersTask, announcementsTask, topicsTask).ConfigureAwait(false);

        var banners = await bannersTask.ConfigureAwait(false);

        var bannerTitles = new HashSet<string>
        (
            banners
                .Where(banner => !string.IsNullOrWhiteSpace(banner.Title))
                .Select(banner => banner.Title),
            StringComparer.Ordinal
        );

        var bannerNewsIds = new HashSet<int>
        (
            banners
                .Select(banner => banner.NewsId)
                .Where(newsId => newsId.HasValue)
                .Select(newsId => newsId!.Value)
        );

        return new()
        {
            Banner = banners,
            News   = await announcementsTask.ConfigureAwait(false),
            Topics =
            [
                .. (await topicsTask.ConfigureAwait(false))
                .Where(news => !IsBannerNews(news, bannerTitles, bannerNewsIds))
            ]
        };
    }

    private static bool IsBannerNews
    (
        News            news,
        HashSet<string> bannerTitles,
        HashSet<int>    bannerNewsIds
    ) =>
        bannerTitles.Contains(news.Title) || bannerNewsIds.Contains(news.ID);

    private static async Task<Banner[]> GetBannersSafeAsync
    (
        IGameLauncher game
    )
    {
        try
        {
            var json       = await DownloadTextWithRetryAsync(game, Links.SDO_NEWS_BANNER_API_URL).ConfigureAwait(false);
            var bannerRoot = JsonSerializer.Deserialize<BannerRoot>(json, JsonOptions);

            return bannerRoot?.Banners ?? [];
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "轮播列表获取失败, 本次资讯不做轮播去重");

            return [];
        }
    }

    private static async Task<News[]> GetCategoryNewsAsync
    (
        IGameLauncher game,
        string        url
    )
    {
        var json     = await DownloadTextWithRetryAsync(game, url).ConfigureAwait(false);
        var newsRoot = JsonSerializer.Deserialize<NewsRoot>(json, JsonOptions);

        return
        [
            .. (newsRoot?.News ?? [])
            .Where(news => !string.Equals(news.Summary.Trim(), HIDDEN_SUMMARY, StringComparison.Ordinal))
        ];
    }

    private static async Task<string> DownloadTextWithRetryAsync
    (
        IGameLauncher game,
        string        url
    )
    {
        Exception? lastException = null;

        for (var attempt = 1; attempt <= NEWS_HTTP_ATTEMPTS; attempt++)
        {
            try
            {
                var bytes = await game.DownloadAsLauncher(url, "*/*").ConfigureAwait(false);
                return Encoding.UTF8.GetString(bytes);
            }
            catch (Exception ex)
            {
                lastException = ex;

                if (attempt < NEWS_HTTP_ATTEMPTS)
                {
                    Log.Warning(ex, "获取新闻数据失败 (第 {Attempt}/{Attempts} 次): {Url}", attempt, NEWS_HTTP_ATTEMPTS, url);
                    await Task.Delay(NEWS_HTTP_RETRY_DELAY).ConfigureAwait(false);
                }
            }
        }

        throw new HttpRequestException($"新闻数据获取失败: {url}", lastException);
    }
}
