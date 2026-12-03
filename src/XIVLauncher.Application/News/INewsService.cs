namespace XIVLauncher.Application.News;

public interface INewsService : IDisposable
{
    event Action<NewsSnapshot>? HeadlinesUpdated;

    event Action<IReadOnlyList<BannerImageData>>? BannersUpdated;

    event Action<string>? LoadFailed;

    void Start();

    void Stop();

    Task RefreshHeadlinesAsync(CancellationToken cancellationToken = default);

    void RefreshNow();

    void RefreshOnActivate();

    IReadOnlyList<Banner> GetBanners();

    string? GetBannerUrl(int index);
}
