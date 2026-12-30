using XIVLauncher.Login.Models;

namespace XIVLauncher.Application.Login;

public sealed class LoginRequest
{
    public required LoginType LoginType { get; init; }

    public required string Username { get; init; }

    public required string Password { get; init; }

    public required bool QuickLoginEnabled { get; init; }

    public bool IsTemporaryAccount { get; init; }

    public string? AreaID { get; init; }

    public string? AreaName { get; init; }

    public required bool ReadWeGameInfo { get; init; }

    public required LoginAfterAction Action { get; init; }

    public bool IsAutomaticLogin { get; init; }
}
