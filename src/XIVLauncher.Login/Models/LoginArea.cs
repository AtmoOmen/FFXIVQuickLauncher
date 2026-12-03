using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using XIVLauncher.Core.Constants;
using XIVLauncher.Core.Http;

namespace XIVLauncher.Login.Models;

public class LoginArea
{
    private static readonly HttpClient Client = XLHTTPClientFactory.Create(TimeSpan.FromSeconds(30), int.MaxValue, DecompressionMethods.None);

    static LoginArea() =>
        Client.Timeout = TimeSpan.FromSeconds(30);

    [JsonPropertyName("Areaid")]
    public string AreaID { get; set; } = null!;

    [JsonPropertyName("AreaStat")]
    public int AreaStatus { get; set; }

    [JsonPropertyName("AreaOrder")]
    public int AreaOrder { get; set; }

    [JsonPropertyName("AreaName")]
    public string AreaName { get; set; } = null!;

    [JsonPropertyName("Areatype")]
    public int AreaType { get; set; }

    [JsonPropertyName("AreaLobby")]
    public string AreaLobby { get; set; } = null!;

    [JsonPropertyName("AreaGm")]
    public string AreaGM { get; set; } = null!;

    [JsonPropertyName("AreaPatch")]
    public string AreaPatch { get; set; } = null!;

    [JsonPropertyName("AreaConfigUpload")]
    public string AreaConfigUpload { get; set; } = null!;

    public static async Task<LoginArea[]> Get()
    {
        var request = new HttpRequestMessage(HttpMethod.Get, Links.SDO_LOGIN_AREA_URL);
        request.Headers.Add("Accept", "*/*");
        request.Headers.Add("Host",   "ff.dorado.sdo.com");

        using var response = await Client.SendAsync(request);
        response.EnsureSuccessStatusCode();

        var text = await response.Content.ReadAsStringAsync();
        var json = text.Trim();
        json = json["var servers=".Length..];
        json = json[..^1];

        return JsonSerializer.Deserialize<LoginArea[]>(json) ?? [];
    }
}
