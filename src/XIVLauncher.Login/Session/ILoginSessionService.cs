using XIVLauncher.Accounts;
using XIVLauncher.Login.Client;
using XIVLauncher.Login.Models;

namespace XIVLauncher.Login.Session;

public interface ILoginSessionService
{
    Task<string> AcquireGameSessionTicketAsync
    (
        GameLaunchContext context,
        CancellationToken cancellationToken = default
    );

    Task<Uri> AcquireWebLoginURIAsync
    (
        GameLaunchContext context,
        string            serviceURL,
        string            appID,
        CancellationToken cancellationToken = default
    );

    Task<OAuthLoginResult?> TrySilentLoginAsync
    (
        XIVAccount        account,
        CancellationToken cancellationToken = default
    );
}
