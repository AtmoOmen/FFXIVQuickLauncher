using System.Text.Json.Serialization;

namespace XIVLauncher.Application.News;

public class NewsRoot
{
    [JsonPropertyName("Data")]
    public News[] News { get; set; } = null!;
}
