namespace XIVLauncher.Application.News;

public sealed record NewsSnapshot
(
    IReadOnlyList<News>   Announcements,
    IReadOnlyList<News>   Topics,
    IReadOnlyList<Banner> Banners
);
