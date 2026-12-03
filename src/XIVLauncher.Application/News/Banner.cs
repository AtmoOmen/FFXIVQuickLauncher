using System.Globalization;
using System.Text.Json.Serialization;

namespace XIVLauncher.Application.News;

public class Banner
{
    [JsonPropertyName("Title")]
    public string Title { get; set; } = null!;

    [JsonPropertyName("HomeImagePath")]
    public Uri LsbBanner { get; set; } = null!;

    [JsonPropertyName("OutLink")]
    public Uri Link { get; set; } = null!;

    [JsonPropertyName("order_priority")]
    public int? OrderPriority { get; set; }

    [JsonPropertyName("fix_order")]
    public int? FixOrder { get; set; }

    public int? NewsID
    {
        get
        {
            var query = Link.Query;

            if (string.IsNullOrWhiteSpace(query))
                return null;

            foreach (var segment in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var pair = segment.Split('=', 2);

                if (!pair[0].Equals("id", StringComparison.OrdinalIgnoreCase))
                    continue;

                var value = pair.Length > 1 ?
                                Uri.UnescapeDataString(pair[1]) :
                                string.Empty;
                return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var newsId) ?
                           newsId :
                           null;
            }

            return null;
        }
    }
}
