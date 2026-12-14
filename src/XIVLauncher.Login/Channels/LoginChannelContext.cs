using System.Net;
using System.Text.Json;
using Serilog;
using XIVLauncher.Accounts.DeviceProfiles;
using XIVLauncher.Core.Constants;
using XIVLauncher.Core.Utilities;
using XIVLauncher.Login.Client;
using XIVLauncher.Login.Exceptions;
using XIVLauncher.Login.Models;

namespace XIVLauncher.Login.Channels;

public sealed class LoginChannelContext : IDisposable
{
    private readonly HttpClient            loginHTTPClient;
    private readonly CookieContainer       loginCookies;
    private readonly DeviceProfileSnapshot deviceProfile;
    private readonly string                casCID;

    private int casDomainMode;
    private int disposeState;

    public LoginChannelContext
    (
        DeviceProfileSnapshot deviceProfile
    )
    {
        ArgumentNullException.ThrowIfNull(deviceProfile);

        this.deviceProfile = deviceProfile;
        loginCookies       = new CookieContainer();
        var loginHandler = new HttpClientHandler
        {
            UseCookies      = true,
            CookieContainer = loginCookies
        };

        loginHTTPClient = new HttpClient(loginHandler);
        casCID          = deviceProfile.CasCid;
        casDomainMode   = 0;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposeState, 1) != 0)
            return;

        loginHTTPClient.Dispose();
    }

    public static LoginResult BuildOkLoginResult
    (
        string                 account,
        string                 sid,
        string?                sessionID,
        string?                autoLoginSessionKey,
        LoginType              loginType,
        string?                tgt           = null,
        string?                guid          = null,
        DeviceProfileSnapshot? deviceProfile = null
    )
    {
        var oath = new OAuthLoginResult
        {
            SessionID        = sessionID ?? string.Empty,
            InputUserID      = account,
            SndaID           = sid,
            QuickLoginSecret = autoLoginSessionKey,
            MaxExpansion     = FFXIV.MAX_EXPANSION,
            LoginType        = loginType,
            TGT              = tgt,
            GUID             = guid,
            DeviceProfile    = deviceProfile
        };

        return new LoginResult
        {
            OAuthLogin = oath,
            State      = LoginState.Ok
        };
    }

    public Task<LoginResponse> GetJSONAsync
    (
        string            endPoint,
        List<string>      paras,
        string?           tgt               = null,
        string            appID             = SdoInfos.LAUNCHER_APP_ID,
        CancellationToken cancellationToken = default
    ) =>
        GetJSONAsSdoClient(endPoint, paras, tgt, appID, cancellationToken);

    public async Task<string> GetGUIDAsync
    (
        CancellationToken cancellationToken = default
    )
    {
        var result = await GetJSONAsSdoClient("getGuid.json", ["generateDynamicKey=1"], cancellationToken: cancellationToken).ConfigureAwait(false);

        return result.ErrorType != 0 ?
                   throw new OAuthLoginException(result.ToString()) :
                   result.Data.GUID;
    }

    public Task<LoginResponse> GetSafePhoneSystemConfigAsync
    (
        CancellationToken cancellationToken = default
    ) =>
        GetJSONAsSdoClient("/authen/v2/getSystemConfig", ["logintype=godown"], cancellationToken: cancellationToken);

    public Task<LoginResponse> InitSafePhoneSmsLoginAsync
    (
        string            account,
        string?           flowID            = null,
        bool              isVoice           = false,
        CancellationToken cancellationToken = default
    )
    {
        var paras = new List<string>(3)
        {
            $"inputUserId={account}",
            $"isVoice={(isVoice ? 1 : 0)}"
        };

        if (!string.IsNullOrWhiteSpace(flowID))
            paras.Add($"flowID={flowID}");

        return GetJSONAsSdoClient("/authen/v2/safePhoneSmsLogin/init", paras, cancellationToken: cancellationToken);
    }

    public Task<LoginResponse> VerifySafePhoneCaptchaAsync
    (
        string flowID,
        string captchaInfo
    ) =>
        GetJSONAsSdoClient("/authen/v2/safePhoneSmsLogin/verifyCaptcha", [$"captchaInfo={captchaInfo}", $"flowID={flowID}"]);

    public Task<LoginResponse> ConfirmSafePhoneSendAsync
    (
        string            flowID,
        bool              isVoice           = false,
        CancellationToken cancellationToken = default
    ) =>
        GetJSONAsSdoClient("/authen/v2/safePhoneSmsLogin/confirmSend", [$"flowID={flowID}", $"isVoice={(isVoice ? 1 : 0)}"], cancellationToken: cancellationToken);

    public Task<LoginResponse> ConfirmSafePhoneLoginAsync
    (
        string            account,
        string            flowID,
        string            verifyCode,
        bool              keepLogin,
        CancellationToken cancellationToken = default
    ) =>
        GetJSONAsSdoClient
        (
            "/authen/v2/safePhoneSmsLogin/confirmLogin",
            [$"flowID={flowID}", $"inputUserId={account}", $"verifyCode={verifyCode}", $"keepLoginFlag={(keepLogin ? 1 : 0)}"],
            cancellationToken: cancellationToken
        );

    public Task<LoginResponse> CheckCodeLoginAsync
    (
        string            guid,
        string            captchaCode,
        bool              keepLogin,
        CancellationToken cancellationToken = default
    )
    {
        var captchaInfo = JsonSerializer.Serialize
        (
            new
            {
                picCode = captchaCode
            }
        );

        return GetJSONAsSdoClient
        (
            "checkCodeLogin.json",
            [
                $"guid={guid}",
                $"password={Uri.EscapeDataString(captchaCode)}",
                "challenge=",
                "validate=",
                "seccode=",
                "outInfo=",
                $"captchaInfo={Uri.EscapeDataString(captchaInfo)}",
                $"keepLoginFlag={(keepLogin ? 1 : 0)}"
            ],
            cancellationToken: cancellationToken
        );
    }

    public async Task<byte[]> DownloadCaptchaImageAsync
    (
        string            captchaURL,
        CancellationToken cancellationToken = default
    )
    {
        var       requestURI = BuildCaptchaURI(captchaURL);
        using var request    = new HttpRequestMessage(HttpMethod.Get, requestURI);
        request.Headers.AddWithoutValidation("Cache-Control", "no-cache");
        request.Headers.AddWithoutValidation
        (
            "User-Agent",
            "Mozilla/4.0 (compatible; MSIE 8.0; Windows NT 5.1; Trident/4.0; Mozilla/4.0 (compatible; MSIE 6.0; Windows NT 5.1; SV1) ; InfoPath.2; .NET CLR 2.0.50727; MS-RTC LM 8; .NET CLR 3.0.04506.648; .NET CLR 3.5.21022; .NET CLR 1.1.4322; .NET CLR 3.0.4506.2152; .NET CLR 3.5.30729)"
        );
        request.Headers.AddWithoutValidation("Host", requestURI.Host);

        using var response = await loginHTTPClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<(string SID, string TGT, string AutoLoginSessionKey)> UpdateAutoLoginSessionKeyAsync
    (
        string            guid,
        string            autoLoginSessionKey,
        CancellationToken cancellationToken = default
    )
    {
        var result = await GetJSONAsSdoClient
                     (
                         "autoLogin.json",
                         [$"autoLoginSessionKey={Uri.EscapeDataString(autoLoginSessionKey)}", $"guid={guid}"],
                         cancellationToken: cancellationToken
                     ).ConfigureAwait(false);
        return result.ReturnCode != 0 ?
                   throw new LoginException(result.ReturnCode, result.Data.FailReason, true) :
                   (result.Data.SndaID, result.Data.Tgt, result.Data.QuickLoginSecret);
    }

    public async Task<(string SID, string TGT, string Key)> ThirdPartyLoginAsync
    (
        string            thirdUserID,
        string            token,
        bool              autoLogin,
        int               autoLoginKeepDays,
        CancellationToken cancellationToken = default
    )
    {
        // WeGame 渠道的 token 来自 sdologin.exe, 绑定的是游戏 appID, thirdPartyLogin 必须用 APP_ID 才能通过校验
        var result = await GetJSONAsSdoClient
                     (
                         "thirdPartyLogin",
                         [
                             "companyid=310", "islimited=0", $"thridUserId={Uri.EscapeDataString(thirdUserID)}", $"token={Uri.EscapeDataString(token)}",
                             autoLogin ?
                                 $"autoLoginFlag=1&autoLoginKeepTime={autoLoginKeepDays}" :
                                 "autoLoginFlag=0&autoLoginKeepTime=0"
                         ],
                         appID: SdoInfos.APP_ID,
                         cancellationToken: cancellationToken
                     ).ConfigureAwait(false);

        return result.ReturnCode != 0 ?
                   throw new LoginException(result.ReturnCode, result.Data.FailReason) :
                   (result.Data.SndaID, result.Data.Tgt, result.Data.QuickLoginSecret);
    }

    public async Task<string?> GetAccountGroupAsync
    (
        string            tgt,
        string            sid,
        CancellationToken cancellationToken = default
    )
    {
        var result = await GetJSONAsSdoClient
                             ("getAccountGroup", [$"serviceURL={Uri.EscapeDataString(Links.SDO_SERVICE_URL)}", $"tgt={tgt}"], cancellationToken: cancellationToken)
                         .ConfigureAwait(false);

        if (result.ReturnCode != 0 || result.ErrorType != 0)
            throw new LoginException(result.ReturnCode, result.Data.FailReason);

        var index = result.Data.SndaIDArray.IndexOf(sid);
        return index < 0 ?
                   throw new LoginException((int)LoginExceptionCode.ScanQrCodeGetAccountFail, "扫描二维码后获取用户名失败") :
                   result.Data.AccountArray[index];
    }

    public async Task<(string TGT, string AutoLoginSessionKey)> AccountGroupLoginAsync
    (
        string            tgt,
        string            sid,
        int               autoLoginKeepDays,
        CancellationToken cancellationToken = default
    )
    {
        var result = await GetJSONAsSdoClient
                     (
                         "accountGroupLogin",
                         [
                             $"serviceURL={Uri.EscapeDataString(Links.SDO_SERVICE_URL)}", $"tgt={tgt}", $"sndaID={sid}", "autoLoginFlag=1",
                             $"autoLoginKeepTime={autoLoginKeepDays}"
                         ],
                         cancellationToken: cancellationToken
                     ).ConfigureAwait(false);

        return result.ReturnCode != 0 ?
                   throw new LoginException(result.ReturnCode, result.Data.FailReason) :
                   (result.Data.Tgt, result.Data.QuickLoginSecret);
    }

    public async Task CancelPushMessageLoginAsync
    (
        string            pushMSGSessionKey,
        string            guid,
        CancellationToken cancellationToken = default
    ) =>
        _ = await GetJSONAsSdoClient
                ("cancelPushMessageLogin.json", [$"pushMsgSessionKey={pushMSGSessionKey}", $"guid={guid}"], cancellationToken: cancellationToken).ConfigureAwait
                (false);

    public async Task<(string PushMSGSerialNum, string PushMSGSessionKey, CancellationTokenSource SlideExpiration)> SendPushMessageAsync
    (
        string            account,
        int               slideExpirationTime,
        CancellationToken cancellationToken = default
    )
    {
        var result = await GetJSONAsSdoClient
                         ("sendPushMessage.json", [$"inputUserId={Uri.EscapeDataString(account)}"], cancellationToken: cancellationToken).ConfigureAwait(false);
        if (result.ReturnCode != 0)
            throw new LoginException(result.ReturnCode, result.Data.FailReason);

        var slideExpiration = new CancellationTokenSource(slideExpirationTime);
        return (result.Data.PushMsgSerialNum, result.Data.PushMsgSessionKey, slideExpiration);
    }

    public async Task<(string CodeKey, byte[] QRCode, CancellationTokenSource CTS)> GetQRCodeAsync
    (
        int               qrCodeExpirationTime,
        CancellationToken cancellationToken = default
    )
    {
        using var response = await SendSdoHTTPRequestAsync(HttpMethod.Get, "getCodeKey.json", ["maxsize=89"], cancellationToken: cancellationToken).ConfigureAwait
                                 (false);
        var cookies = response.Headers.TryGetValues("Set-Cookie", out var setCookieValues) ?
                          setCookieValues :
                          [];
        var codeKey = cookies.FirstOrDefault(x => x.StartsWith("CODEKEY=", StringComparison.Ordinal))?.Split(';')[0];
        codeKey = codeKey?.Split('=')[1];
        if (string.IsNullOrEmpty(codeKey))
            throw new OAuthLoginException("QRCode下载失败");

        var qrCodeExpiration = new CancellationTokenSource(qrCodeExpirationTime);

        try
        {
            using var linkedCancellationSource = CancellationTokenSource.CreateLinkedTokenSource(qrCodeExpiration.Token, cancellationToken);
            var       bytes                    = await response.Content.ReadAsByteArrayAsync(linkedCancellationSource.Token).ConfigureAwait(false);
            return (codeKey, bytes, qrCodeExpiration);
        }
        catch
        {
            qrCodeExpiration.Dispose();
            throw;
        }
    }

    /// <summary>
    ///     使用 GAME_APP_ID 从已有 TGT 实时换取 session ticket
    /// </summary>
    public async Task<string> GetSessionIDAsync
    (
        string            tgt,
        string            guid,
        CancellationToken cancellationToken = default
    )
    {
        _ = await GetPromotionInfoAsync(tgt, appID: SdoInfos.APP_ID, cancellationToken: cancellationToken).ConfigureAwait(false);
        return await SsoLoginAsync(tgt, guid, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    public async Task<Uri> GetWebLoginURIAsync
    (
        string            tgt,
        string            guid,
        string            serviceURL,
        string            appID,
        CancellationToken cancellationToken = default
    )
    {
        if (!Uri.TryCreate(serviceURL, UriKind.Absolute, out var serviceURI) ||
            serviceURI.Scheme != Uri.UriSchemeHttps)
            throw new ArgumentException("Service URL 必须是有效的 HTTPS 地址", nameof(serviceURL));

        if (string.IsNullOrWhiteSpace(appID))
            throw new ArgumentException("App ID 不能为空", nameof(appID));

        _ = await GetPromotionInfoAsync(tgt, serviceURL, appID, cancellationToken).ConfigureAwait(false);
        var ticket = await SsoLoginAsync(tgt, guid, appID, cancellationToken).ConfigureAwait(false);
        return BuildWebLoginURI(serviceURI, ticket);
    }

    private static LoginResponse DeserializeLoginResponse
    (
        string endPoint,
        string reply
    )
    {
        try
        {
            var result = JsonSerializer.Deserialize<LoginResponse>(reply)!;
            Log.Information
            (
                "{EndPoint}:ErrorType={ResultErrorType}:ReturnCode={ResultReturnCode}:FailReason:{DataFailReason}:NextAction={DataNextAction}",
                endPoint,
                result.ErrorType,
                result.ReturnCode,
                result.Data.FailReason,
                result.Data.NextAction
            );
            return result;
        }
        catch (JsonException ex)
        {
            throw new JsonException($"{ex.Message}\n {reply}");
        }
    }

    private async Task<HttpResponseMessage> SendSdoHTTPRequestAsync
    (
        HttpMethod            method,
        string                endPoint,
        IReadOnlyList<string> paras,
        string?               tgt               = null,
        string                appID             = SdoInfos.LAUNCHER_APP_ID,
        CancellationToken     cancellationToken = default
    )
    {
        using var request = GetSdoHTTPRequestMessage(method, endPoint, paras, tgt, appID);
        return await loginHTTPClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
    }

    private HttpRequestMessage GetSdoHTTPRequestMessage
    (
        HttpMethod            method,
        string                endPoint,
        IReadOnlyList<string> paras,
        string?               tgt   = null,
        string                appID = SdoInfos.LAUNCHER_APP_ID
    )
    {
        var request = new HttpRequestMessage(method, BuildSdoRequestURI(endPoint, paras, appID));
        request.Headers.AddWithoutValidation("Cache-Control", "no-cache");
        request.Headers.AddWithoutValidation
        (
            "User-Agent",
            "Mozilla/4.0 (compatible; MSIE 8.0; Windows NT 5.1; Trident/4.0; Mozilla/4.0 (compatible; MSIE 6.0; Windows NT 5.1; SV1) ; InfoPath.2; .NET CLR 2.0.50727; MS-RTC LM 8; .NET CLR 3.0.04506.648; .NET CLR 3.5.21022; .NET CLR 1.1.4322; .NET CLR 3.0.4506.2152; .NET CLR 3.5.30729)"
        );
        request.Headers.AddWithoutValidation("Host", request.RequestUri!.Host);

        if (endPoint is "ssoLogin.json" or "getPromotionInfo.json")
            request.Headers.AddWithoutValidation("Cookie", $"CASTGC={tgt}; CAS_LOGIN_STATE=1");

        var hasCid = loginCookies.GetAllCookies().Any(cookie => string.Equals(cookie.Name, "CASCID", StringComparison.OrdinalIgnoreCase));
        if (!hasCid)
            request.Headers.AddWithoutValidation("Cookie", $"CASCID={casCID}; SECURE_CASCID={casCID};");

        return request;
    }

    private Uri BuildSdoRequestURI
    (
        string                endPoint,
        IReadOnlyList<string> paras,
        string                appID
    )
    {
        var allParas = new List<string>(paras.Count + 20);
        allParas.AddRange(paras);
        allParas.AddRange
        (
            [
                "authenSource=1",
                $"appID={appID}",
                "areaId=1",
                $"appIdSite={appID}",
                "locale=zh_CN",
                "productId=4",
                "frameType=1",
                "endpointOS=1",
                "version=21",
                "customSecurityLevel=2",
                $"deviceId={deviceProfile.DeviceID}",
                "thirdLoginExtern=0",
                $"macId={deviceProfile.MacAddress}",
                "epIp=",
                $"epName={deviceProfile.HostName}",
                "extendInfo=",
                "sdoVersion=",
                "runTimeId=",
                "productVersion=",
                "tag=0"
            ]
        );

        var casDomain = Volatile.Read(ref casDomainMode) == 0 ?
                            SdoInfos.GLOBAL_CAS_DOMAIN :
                            SdoInfos.FALLBACK_CAS_DOMAIN;
        var requestPath = endPoint.StartsWith('/') ?
                              endPoint :
                              $"/authen/{endPoint}";
        var queryString = string.Join("&", allParas);

        return new UriBuilder(Uri.UriSchemeHttps, casDomain)
        {
            Path  = requestPath,
            Query = queryString
        }.Uri;
    }

    private Uri BuildCaptchaURI
    (
        string captchaURL
    )
    {
        if (Uri.TryCreate(captchaURL, UriKind.Absolute, out var absoluteUri))
            return absoluteUri;

        var casDomain = Volatile.Read(ref casDomainMode) == 0 ?
                            SdoInfos.GLOBAL_CAS_DOMAIN :
                            SdoInfos.FALLBACK_CAS_DOMAIN;
        var requestPath = captchaURL.StartsWith('/')                                   ? captchaURL
                          : captchaURL.StartsWith("authen/", StringComparison.Ordinal) ? $"/{captchaURL}"
                                                                                         : $"/authen/{captchaURL}";

        return new UriBuilder(Uri.UriSchemeHttps, casDomain)
        {
            Path = requestPath
        }.Uri;
    }

    private static Uri BuildWebLoginURI
    (
        Uri    serviceURI,
        string ticket
    )
    {
        var uriBuilder      = new UriBuilder(serviceURI);
        var ticketParameter = $"ticket={Uri.EscapeDataString(ticket)}";
        uriBuilder.Query = string.IsNullOrEmpty(uriBuilder.Query) ?
                               ticketParameter :
                               $"{uriBuilder.Query.TrimStart('?')}&{ticketParameter}";
        return uriBuilder.Uri;
    }

    private async Task<LoginResponse> GetJSONAsSdoClient
    (
        string                endPoint,
        IReadOnlyList<string> paras,
        string?               tgt               = null,
        string                appID             = SdoInfos.LAUNCHER_APP_ID,
        CancellationToken     cancellationToken = default
    )
    {
        Exception? lastException = null;

        for (var attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                using var response = await SendSdoHTTPRequestAsync(HttpMethod.Get, endPoint, paras, tgt, appID, cancellationToken).ConfigureAwait(false);
                var       reply    = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                return DeserializeLoginResponse(endPoint, reply);
            }
            catch (Exception ex) when (ex is not OperationCanceledException && attempt == 0 && TrySwitchToFallbackDomain(ex))
            {
            }
            catch (Exception ex)
            {
                lastException = ex;
                break;
            }
        }

        throw lastException ?? new InvalidOperationException("Failed to request SDO login endpoint");
    }

    private bool TrySwitchToFallbackDomain
    (
        Exception ex
    )
    {
        if (Interlocked.CompareExchange(ref casDomainMode, 1, 0) != 0)
            return false;

        Log.Error(ex, "[LoginChannelContext] GetJSONAsSdoClient 发生异常，切换备用域名");
        return true;
    }

    private async Task<string> SsoLoginAsync
    (
        string            tgt,
        string            guid,
        string            appID             = SdoInfos.APP_ID,
        CancellationToken cancellationToken = default
    )
    {
        var result = await GetJSONAsSdoClient("ssoLogin.json", [$"tgt={tgt}", $"guid={guid}"], tgt, appID, cancellationToken).ConfigureAwait(false);
        return result.ReturnCode != 0 ?
                   throw new LoginException(result.ReturnCode, result.Data.FailReason) :
                   result.Data.Ticket;
    }

    private async Task<LoginResponse> GetPromotionInfoAsync
    (
        string            tgt,
        string?           serviceURL        = null,
        string            appID             = SdoInfos.APP_ID,
        CancellationToken cancellationToken = default
    )
    {
        var paras = new List<string> { $"tgt={tgt}" };
        if (serviceURL != null)
            paras.Add($"serviceUrl={Uri.EscapeDataString(serviceURL)}");

        var result = await GetJSONAsSdoClient("getPromotionInfo.json", paras, tgt, appID, cancellationToken).ConfigureAwait(false);
        return result.ReturnCode != 0 ?
                   throw new LoginException(result.ReturnCode, result.Data.FailReason) :
                   result;
    }
}
