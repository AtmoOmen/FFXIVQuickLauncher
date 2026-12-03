using XIVLauncher.Login.Models;

namespace XIVLauncher.Login.Client;

/// <summary>
///     按登录类型选择渠道并执行登录.
/// </summary>
public interface ILoginClient
{
    Task<LoginResult> LoginAsync
    (
        LoginType         loginType,
        LoginRequest      request,
        CancellationToken cancellationToken = default
    );

    Task<LoginResult> LoginWithFallback
    (
        LoginType                     loginType,
        LoginType                     fallbackLoginType,
        Func<LoginType, LoginRequest> requestFactory,
        CancellationToken             cancellationToken = default
    );
}
