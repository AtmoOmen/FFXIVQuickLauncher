using XIVLauncher.Login.Client;
using XIVLauncher.Login.Exceptions;
using XIVLauncher.Login.Models;

namespace XIVLauncher.Login.Channels;

public sealed class QRCodeLoginChannel
(
    LoginChannelContext context
) : ILoginChannel
{
    public        LoginType Type => LoginType.QRCode;
    private const int       QR_CODE_EXPIRATION_TIME = 300 * 1000;
    private const int       AUTO_LOGIN_KEEP_DAYS    = 30;

    public async Task<LoginResult> LoginAsync
    (
        LoginRequest      request,
        CancellationToken cancellationToken = default
    )
    {
        if (request.LoginCancellationTokenSource == null)
            throw new LoginException((int)LoginExceptionCode.ScanTimeoutOrCanceled, "登录取消令牌不能为空");

        var     guid    = await context.GetGUIDAsync(cancellationToken).ConfigureAwait(false);
        string? sndaID  = null;
        string? tgt     = null;
        string? account = null;

        while (!request.LoginCancellationTokenSource.IsCancellationRequested)
        {
            var       qrCodeResult = await context.GetQRCodeAsync(QR_CODE_EXPIRATION_TIME, cancellationToken).ConfigureAwait(false);
            using var expiration   = qrCodeResult.CTS;
            request.ShowQRCode?.Invoke(qrCodeResult.QRCode);
            (sndaID, tgt, account) = await WaitForScanAsync(qrCodeResult.CodeKey, guid, expiration, request.LoginCancellationTokenSource).ConfigureAwait(false);
            if (sndaID != null)
                break;
        }

        cancellationToken.ThrowIfCancellationRequested();
        var newAccount = await context.GetAccountGroupAsync(tgt!, sndaID!, cancellationToken).ConfigureAwait(false);
        account = string.IsNullOrEmpty(account) ?
                      newAccount :
                      account;
        string? autoLoginSessionKey = null;
        if (request.QuickLoginEnabled)
            (tgt, autoLoginSessionKey) = await context.AccountGroupLoginAsync(tgt!, sndaID!, AUTO_LOGIN_KEEP_DAYS, cancellationToken).ConfigureAwait(false);

        return LoginChannelContext.BuildOkLoginResult
        (
            account!,
            sndaID!,
            null,
            request.QuickLoginEnabled ?
                autoLoginSessionKey :
                null,
            LoginType.QRCode,
            tgt,
            guid,
            request.DeviceProfile
        );
    }

    private async Task<(string sndaId, string tgt, string account)> WaitForScanAsync
    (
        string                  codeKey,
        string                  guid,
        CancellationTokenSource qrCodeExpiration,
        CancellationTokenSource userCancel
    )
    {
        while (!qrCodeExpiration.IsCancellationRequested && !userCancel.IsCancellationRequested)
        {
            var result = await context.GetJSONAsync
                         (
                             "codeKeyLogin.json",
                             [$"codeKey={codeKey}", $"guid={guid}", "autoLoginFlag=1", $"autoLoginKeepTime={AUTO_LOGIN_KEEP_DAYS}", "maxsize=97"],
                             cancellationToken: userCancel.Token
                         ).ConfigureAwait(false);

            switch (result.ReturnCode)
            {
                case 0 when result.Data.NextAction == 0:
                    return (result.Data.SndaID, result.Data.Tgt, result.Data.InputUserID);

                case (int)LoginExceptionCode.QrCodeVerifyFailed:
                    await Task.Delay(1000, userCancel.Token).ConfigureAwait(false);
                    continue;
            }

            if (result.Data.FailReason == "二维码不存在或已过期，请重试")
                throw new LoginException((int)LoginExceptionCode.ScanTimeoutOrCanceled, result.Data.FailReason);

            throw new OAuthLoginException(result.Data.FailReason);
        }

        if (userCancel.IsCancellationRequested)
            throw new LoginException((int)LoginExceptionCode.ScanTimeoutOrCanceled, "登录超时或被取消");

        throw new LoginException((int)LoginExceptionCode.ScanTimeoutOrCanceled, "二维码不存在或已过期，请重试");
    }
}
