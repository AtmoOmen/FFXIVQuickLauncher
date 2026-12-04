using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using XIVLauncher.Core.Constants;
using XIVLauncher.Core.Http;

namespace XIVLauncher.Game;

public sealed class GameServerEndpoint
{
    private static readonly HttpClient Client = XLHTTPClientFactory.Create(TimeSpan.FromSeconds(30), int.MaxValue, DecompressionMethods.None);

    private static GameServerEndpoint? CachedEndpoint;

    [JsonPropertyName("AreaLobby")]
    public string LobbyHost { get; set; } = string.Empty;

    [JsonPropertyName("AreaGm")]
    public string GMServerHost { get; set; } = string.Empty;

    [JsonPropertyName("AreaConfigUpload")]
    public string SaveDataBankHost { get; set; } = string.Empty;

    public static async Task<GameServerEndpoint> ResolveAsync
    (
        CancellationToken cancellationToken = default
    )
    {
        var cachedEndpoint = Volatile.Read(ref CachedEndpoint);
        if (cachedEndpoint != null)
            return cachedEndpoint;

        var request = new HttpRequestMessage(HttpMethod.Get, Links.SDO_LOGIN_AREA_URL);
        request.Headers.Add("Accept", "*/*");
        request.Headers.Add("Host",   "ff.dorado.sdo.com");

        using var response = await Client.SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        var json = text.Trim();
        json = json["var servers=".Length..];
        json = json[..^1];

        var endpoints = JsonSerializer.Deserialize<GameServerEndpoint[]>(json) ?? [];
        var endpoint = endpoints.FirstOrDefault
        (candidate =>
             !string.IsNullOrWhiteSpace(candidate.LobbyHost)    &&
             !string.IsNullOrWhiteSpace(candidate.GMServerHost) &&
             !string.IsNullOrWhiteSpace(candidate.SaveDataBankHost)
        );

        if (endpoint == null)
            throw new InvalidDataException("未能解析有效的服务器信息");

        Volatile.Write(ref CachedEndpoint, endpoint);
        return endpoint;
    }
}
