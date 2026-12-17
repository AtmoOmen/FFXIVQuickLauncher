using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Serilog;
using XIVLauncher.Application.News;
using XIVLauncher.Windows.ViewModel.Main.Models;

namespace XIVLauncher.Windows.Main;

/// <summary>
///     新闻列表控件, 按公告与资讯分栏展示官方新闻
/// </summary>
public partial class NewsListControl
{
    private const int ANNOUNCEMENT_PREVIEW_COUNT = 2;
    private const int TOPIC_PREVIEW_COUNT        = 8;

    private IReadOnlyList<News> announcements = [];
    private IReadOnlyList<News> topics        = [];
    private NewsTabMode         currentTab    = NewsTabMode.All;

    /// <summary>
    ///     新闻被点击时触发, 参数为被点击的 News
    /// </summary>
    public event Action<News>? NewsClicked;

    /// <summary>
    ///     请求打开官网新闻中心时触发
    /// </summary>
    public event Action? NewsCenterClicked;

    public event Func<Task>? RefreshRequested;

    public IAsyncRelayCommand RefreshCommand { get; }

    public NewsListControl()
    {
        RefreshCommand = new AsyncRelayCommand(RefreshAsync);
        InitializeComponent();
    }

    /// <summary>
    ///     展示加载态
    /// </summary>
    public void ShowLoading()
    {
        LoadingProgressBar.IsIndeterminate = true;
        LoadingPanel.Visibility            = Visibility.Visible;
        ErrorPanel.Visibility              = Visibility.Collapsed;
        StatusOverlay.Visibility           = Visibility.Visible;
    }

    /// <summary>
    ///     展示错误态
    /// </summary>
    public void ShowError
    (
        string message
    )
    {
        ErrorText.Text                     = message;
        LoadingProgressBar.IsIndeterminate = false;
        LoadingPanel.Visibility            = Visibility.Collapsed;
        ErrorPanel.Visibility              = Visibility.Visible;
        StatusOverlay.Visibility           = Visibility.Visible;
    }

    /// <summary>
    ///     设置公告与资讯数据源
    /// </summary>
    public void SetHeadlines
    (
        IReadOnlyList<News> announcementItems,
        IReadOnlyList<News> topicItems
    )
    {
        announcements                      = announcementItems;
        topics                             = topicItems;
        LoadingProgressBar.IsIndeterminate = false;
        StatusOverlay.Visibility           = Visibility.Collapsed;

        RebuildVisibleItems();
    }

    private void RebuildVisibleItems()
    {
        var items = new List<object>();

        switch (currentTab)
        {
            case NewsTabMode.Announcements:
                items.AddRange(announcements.Select(news => new NewsDisplayItem(news)));
                break;

            case NewsTabMode.Topics:
                items.AddRange(topics.Select(news => new NewsDisplayItem(news)));
                break;

            default:
                AppendOverviewItems(items);
                break;
        }

        NewsItemsControl.ItemsSource = items;
        NewsScrollViewer.ScrollToTop();
    }

    private void AppendOverviewItems
    (
        List<object> items
    )
    {
        if (announcements.Count > 0)
        {
            items.Add
            (
                new NewsSectionHeader
                {
                    Title          = "公告",
                    Subtitle       = "NEWS",
                    IsAnnouncement = true,
                    IsFirst        = true
                }
            );

            var visibleCount = Math.Min(ANNOUNCEMENT_PREVIEW_COUNT, announcements.Count);

            items.AddRange(announcements.Take(visibleCount).Select(news => new NewsDisplayItem(news)));
        }

        if (topics.Count == 0)
            return;

        items.Add
        (
            new NewsSectionHeader
            {
                Title          = "资讯",
                Subtitle       = "TOPICS",
                IsAnnouncement = false,
                IsFirst        = announcements.Count == 0
            }
        );

        items.AddRange(topics.Take(TOPIC_PREVIEW_COUNT).Select(news => new NewsDisplayItem(news)));
    }

    private void CategoryTab_OnChecked
    (
        object          sender,
        RoutedEventArgs e
    )
    {
        if (NewsItemsControl is null)
            return;

        if (sender is not RadioButton { Tag: string tabKey })
            return;

        if (!Enum.TryParse(tabKey, out NewsTabMode mode))
            return;

        currentTab = mode;
        RebuildVisibleItems();
    }

    private void NewsRow_OnMouseLeftButtonUp
    (
        object               sender,
        MouseButtonEventArgs e
    )
    {
        if (e.ChangedButton != MouseButton.Left)
            return;

        if (sender is not FrameworkElement { DataContext: NewsDisplayItem item })
            return;

        NewsClicked?.Invoke(item.Source);
    }

    private async Task RefreshAsync()
    {
        if (RefreshRequested is not { } refresh)
            return;

        try
        {
            await refresh();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "手动刷新新闻时发生异常");
            ShowError("无法获取公告信息");
        }
    }

    private void NewsCenterButton_OnClick
    (
        object          sender,
        RoutedEventArgs e
    ) =>
        NewsCenterClicked?.Invoke();

    private enum NewsTabMode
    {
        All,
        Announcements,
        Topics
    }
}
