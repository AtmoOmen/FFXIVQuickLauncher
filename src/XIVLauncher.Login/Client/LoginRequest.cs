using XIVLauncher.Accounts.DeviceProfiles;
using XIVLauncher.Login.Models;

namespace XIVLauncher.Login.Client;

public sealed class LoginRequest
{
    public string                                 Account                      { get; init; } = string.Empty;
    public string                                 Secret                       { get; init; } = string.Empty;
    public bool                                   QuickLoginEnabled            { get; init; }
    public string?                                AreaID                       { get; init; }
    public DeviceProfileSnapshot                  DeviceProfile                { get; init; } = FakeMachineInfo.CreateSnapshot();
    public CancellationTokenSource?               LoginCancellationTokenSource { get; init; }
    public Action<byte[]>?                        ShowQRCode                   { get; init; }
    public Action<string>?                        ShowVerificationCode         { get; init; }
    public Action<string>?                        ShowLoginMessage             { get; init; }
    public Func<string, string, string, string?>? PromptTextInput              { get; init; }
    public Func<LoginCaptchaChallenge, string?>?  PromptCaptchaInput           { get; init; }

    public static LoginRequest Create
    (
        string                                 account,
        string                                 secret,
        bool                                   quickLoginEnabled,
        DeviceProfileSnapshot                  deviceProfile,
        CancellationTokenSource?               loginCancellationTokenSource,
        Action<byte[]>?                        showQRCode,
        Action<string>?                        showVerificationCode,
        Action<string>?                        showLoginMessage,
        Func<string, string, string, string?>? promptTextInput,
        Func<LoginCaptchaChallenge, string?>?  promptCaptchaInput,
        string?                                areaID = null
    ) =>
        new()
        {
            Account                      = account,
            Secret                       = secret,
            QuickLoginEnabled            = quickLoginEnabled,
            AreaID                       = areaID,
            DeviceProfile                = deviceProfile,
            LoginCancellationTokenSource = loginCancellationTokenSource,
            ShowQRCode                   = showQRCode,
            ShowVerificationCode         = showVerificationCode,
            ShowLoginMessage             = showLoginMessage,
            PromptTextInput              = promptTextInput,
            PromptCaptchaInput           = promptCaptchaInput
        };
}
