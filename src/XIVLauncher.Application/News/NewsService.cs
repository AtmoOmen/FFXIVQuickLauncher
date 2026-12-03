using Serilog;
using XIVLauncher.Game;

namespace XIVLauncher.Application.News;

public sealed class NewsService
(
    IGameLauncher gameLauncher
) : INewsService
{
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromMinutes(10);

    private static readonly TimeSpan ActivateCooldown = TimeSpan.FromMinutes(5);

    private readonly Lock lifecycleLock = new();

    private PeriodicTimer?           refreshTimer;
    private CancellationTokenSource? refreshCts;
    private Headlines?               headlines;
    private Banner[]                 banners = [];
    private long                     lastActivateRefreshTicks;
    private int                      isRefreshingHeadlines;
    private int                      pendingHeadlinesRefresh;
    private bool                     isDisposed;

    public event Action<NewsSnapshot>? HeadlinesUpdated;

    public event Action<IReadOnlyList<BannerImageData>>? BannersUpdated;

    public event Action<string>? LoadFailed;

    public void Start()
    {
        CancellationToken token;
        PeriodicTimer     timer;

        lock (lifecycleLock)
        {
            ObjectDisposedException.ThrowIf(isDisposed, this);

            if (refreshTimer != null)
                return;

            timer        = new PeriodicTimer(RefreshInterval);
            refreshTimer = timer;
            refreshCts   = new CancellationTokenSource();
            token        = refreshCts.Token;
        }

        _ = RunPeriodicRefreshAsync(timer, token);
    }

    public void Stop()
    {
        PeriodicTimer?           timer;
        CancellationTokenSource? cts;

        lock (lifecycleLock)
        {
            timer        = refreshTimer;
            cts          = refreshCts;
            refreshTimer = null;
            refreshCts   = null;
        }

        if (cts != null)
        {
            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // ignored
            }

            cts.Dispose();
        }

        timer?.Dispose();
    }

    public void Dispose()
    {
        lock (lifecycleLock)
        {
            if (isDisposed)
                return;

            isDisposed = true;
        }

        Stop();
    }

    public void RefreshNow() =>
        _ = RefreshHeadlinesSafeAsync();

    public void RefreshOnActivate()
    {
        var nowTicks  = DateTimeOffset.UtcNow.UtcTicks;
        var lastTicks = Volatile.Read(ref lastActivateRefreshTicks);

        if (lastTicks != 0 && nowTicks - lastTicks < ActivateCooldown.Ticks)
            return;

        if (Interlocked.CompareExchange(ref lastActivateRefreshTicks, nowTicks, lastTicks) != lastTicks)
            return;

        RefreshNow();
    }

    public async Task RefreshHeadlinesAsync
    (
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        Volatile.Write(ref pendingHeadlinesRefresh, 1);

        if (Interlocked.CompareExchange(ref isRefreshingHeadlines, 1, 0) != 0)
            return;

        try
        {
            while (true)
            {
                Interlocked.Exchange(ref pendingHeadlinesRefresh, 0);

                if (cancellationToken.IsCancellationRequested)
                    break;

                await SetupNewsAsync(cancellationToken).ConfigureAwait(false);

                if (Volatile.Read(ref pendingHeadlinesRefresh) == 0)
                    break;
            }
        }
        finally
        {
            Interlocked.Exchange(ref isRefreshingHeadlines, 0);
        }

        if (!cancellationToken.IsCancellationRequested && Volatile.Read(ref pendingHeadlinesRefresh) != 0)
            await RefreshHeadlinesAsync(cancellationToken).ConfigureAwait(false);
    }

    public IReadOnlyList<Banner> GetBanners() =>
        Volatile.Read(ref banners);

    public string? GetBannerURL
    (
        int index
    )
    {
        var currentBanners = Volatile.Read(ref banners);

        if (index < 0 || index >= currentBanners.Length)
            return null;

        return currentBanners[index].Link.ToString();
    }

    private async Task RunPeriodicRefreshAsync
    (
        PeriodicTimer     timer,
        CancellationToken cancellationToken
    )
    {
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                await RefreshHeadlinesAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // ignored
        }
        catch (Exception ex)
        {
            Log.Error(ex, "新闻定时刷新循环异常退出");
        }
    }

    private async Task RefreshHeadlinesSafeAsync()
    {
        try
        {
            await RefreshHeadlinesAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "刷新新闻时发生未预期异常");
        }
    }

    private async Task SetupNewsAsync
    (
        CancellationToken cancellationToken
    )
    {
        Headlines refreshedHeadlines;

        try
        {
            refreshedHeadlines = await Headlines.GetHeadlinesAsync(gameLauncher).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            if (Volatile.Read(ref headlines) == null)
            {
                Log.Error(ex, "Could not get news");
                LoadFailed?.Invoke("无法获取公告信息");
            }
            else
            {
                Log.Warning(ex, "新闻刷新失败, 稍后自动重试");
            }

            return;
        }

        if (cancellationToken.IsCancellationRequested)
            return;

        Volatile.Write(ref headlines, refreshedHeadlines);

        var snapshot = new NewsSnapshot(refreshedHeadlines.News, refreshedHeadlines.Topics, refreshedHeadlines.Banner);
        HeadlinesUpdated?.Invoke(snapshot);

        Log.Information
        (
            "新闻已刷新, 公告 {AnnouncementCount} 条, 资讯 {TopicCount} 条",
            refreshedHeadlines.News.Length,
            refreshedHeadlines.Topics.Length
        );

        await SetupBannersAsync(refreshedHeadlines.Banner, cancellationToken).ConfigureAwait(false);
    }

    private async Task SetupBannersAsync
    (
        Banner[]          bannerItems,
        CancellationToken cancellationToken
    )
    {
        if (bannerItems.Length == 0)
            return;

        var bannerImages = new BannerImageData[bannerItems.Length];

        try
        {
            await Task.WhenAll
            (
                Enumerable.Range(0, bannerItems.Length)
                          .Select
                          (async bannerIndex =>
                              {
                                  var banner     = bannerItems[bannerIndex];
                                  var imageBytes = await gameLauncher.DownloadAsLauncher(banner.LsbBanner.ToString()).ConfigureAwait(false);
                                  bannerImages[bannerIndex] = new BannerImageData(banner, imageBytes);
                              }
                          )
            ).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "轮播图下载失败, 保留当前轮播");
            return;
        }

        if (cancellationToken.IsCancellationRequested)
            return;

        Volatile.Write(ref banners, bannerItems);
        BannersUpdated?.Invoke(bannerImages);
        Log.Information("轮播已刷新, 共 {BannerCount} 张", bannerImages.Length);
    }
}
