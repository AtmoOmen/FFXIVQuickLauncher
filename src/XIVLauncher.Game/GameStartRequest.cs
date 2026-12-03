using XIVLauncher.Core;

namespace XIVLauncher.Game;

public sealed record GameStartRequest
(
    string                      EXEPath,
    string                      WorkingDirectory,
    string                      Arguments,
    IDictionary<string, string> Environment,
    DPIAwareness                DpiAwareness
);
