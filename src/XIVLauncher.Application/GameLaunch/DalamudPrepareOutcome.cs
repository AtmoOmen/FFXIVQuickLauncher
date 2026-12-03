namespace XIVLauncher.Application.GameLaunch;

public sealed record DalamudPrepareOutcome
(
    DalamudPrepareResult Result,
    string?              ErrorMessage
);
