using System.Text.Json.Serialization;

namespace XIVLauncher.Application.News;

public class BannerRoot
{
    [JsonPropertyName("Data")]
    public Banner[] Banners { get; set; } = null!;
}
