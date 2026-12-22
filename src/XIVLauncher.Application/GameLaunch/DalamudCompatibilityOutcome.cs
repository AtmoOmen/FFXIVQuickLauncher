namespace XIVLauncher.Application.GameLaunch;

public sealed record DalamudCompatibilityOutcome
(
    bool                            IsCompatible,
    string?                         ErrorMessage,
    DalamudCompatibilityFailureKind FailureKind
);
