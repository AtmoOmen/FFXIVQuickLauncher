using XIVLauncher.Game;
using XIVLauncher.Login.Client;

namespace XIVLauncher.Login.Models;

public sealed class GameLaunchContext
(
    LoginResult    loginResult,
    XIVAccountType accountType,
    string?        areaID             = null,
    string?        areaName           = null,
    bool           isTemporarySession = false
)
{
    public LoginResult    LoginResult        { get; set; } = loginResult;
    public XIVAccountType AccountType        { get; }      = accountType;
    public string?        AreaID             { get; }      = areaID;
    public string?        AreaName           { get; }      = areaName;
    public bool           IsTemporarySession { get; }      = isTemporarySession;
    public bool           IsSessionExpired   { get; set; }
}
