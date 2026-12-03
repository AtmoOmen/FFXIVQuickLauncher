namespace XIVLauncher.Application.GameLaunch;

public sealed record GameLaunchFailure
(
    string  Summary,
    string? Actionable,
    string? Description
);
