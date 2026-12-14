using XIVLauncher.Game;
using XIVLauncher.Login.Client;

namespace XIVLauncher.Login.Models;

public sealed class GameLaunchContext
(
    LoginResult    loginResult,
    XIVAccountType accountType
)
{
    public LoginResult    LoginResult      { get; set; } = loginResult;
    public XIVAccountType AccountType      { get; }      = accountType;
    public bool           IsSessionExpired { get; set; }
}
