using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using XIVLauncher.Core.Constants;
using XIVLauncher.Core.Http;

namespace XIVLauncher.Game;

public sealed class GameServerEndpoint
{
    private static readonly HttpClient Client = XLHTTPClientFactory.Create(TimeSpan.FromSeconds(30), int.MaxValue, DecompressionMethods.None);

    private static GameServerEndpoint[]? CachedEndpoints;

    [JsonPropertyName("Areaid")]
    public string AreaID { get; set; } = string.Empty;

    [JsonPropertyName("AreaName")]
    public string AreaName { get; set; } = string.Empty;

    [JsonPropertyName("AreaOrder")]
    public int AreaOrder { get; set; }

    [JsonPropertyName("AreaLobby")]
    public string LobbyHost { get; set; } = string.Empty;

    [JsonPropertyName("AreaGm")]
    public string GMServerHost { get; set; } = string.Empty;

    [JsonPropertyName("AreaConfigUpload")]
    public string SaveDataBankHost { get; set; } = string.Empty;

    public static async Task<GameServerEndpoint[]> ResolveAllAsync
    (
        CancellationToken cancellationToken = default
    )
    {
        var cachedEndpoints = Volatile.Read(ref CachedEndpoints);
        if (cachedEndpoints != null)
            return cachedEndpoints;

        var request = new HttpRequestMessage(HttpMethod.Get, Links.SDO_LOGIN_AREA_URL);
        request.Headers.Add("Accept", "*/*");
        request.Headers.Add("Host",   "ff.dorado.sdo.com");

        using var response = await Client.SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        var json = text.Trim();
        json = json["var servers=".Length..];
        json = json[..^1];

        var endpoints = (JsonSerializer.Deserialize<GameServerEndpoint[]>(json) ?? [])
                        .Where
                        (candidate =>
                             !string.IsNullOrWhiteSpace(candidate.AreaID)       &&
                             !string.IsNullOrWhiteSpace(candidate.AreaName)     &&
                             !string.IsNullOrWhiteSpace(candidate.LobbyHost)    &&
                             !string.IsNullOrWhiteSpace(candidate.GMServerHost) &&
                             !string.IsNullOrWhiteSpace(candidate.SaveDataBankHost)
                        )
                        .ToArray();

        if (endpoints.Length == 0)
            throw new InvalidDataException("未能解析有效的服务器信息");

        Volatile.Write(ref CachedEndpoints, endpoints);
        return endpoints;
    }

    public static async Task<GameServerEndpoint> ResolveAsync
    (
        string?           areaID            = null,
        CancellationToken cancellationToken = default
    )
    {
        var endpoints = await ResolveAllAsync(cancellationToken).ConfigureAwait(false);

        if (string.IsNullOrWhiteSpace(areaID))
            return endpoints[0];

        var matched = endpoints.FirstOrDefault(candidate => string.Equals(candidate.AreaID, areaID, StringComparison.Ordinal));
        return matched ?? throw new InvalidDataException($"未能解析大区 {areaID} 对应的服务器信息");
    }
}
