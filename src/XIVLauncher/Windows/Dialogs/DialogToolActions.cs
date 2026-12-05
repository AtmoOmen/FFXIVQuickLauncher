namespace XIVLauncher.Windows.Dialogs;

[Flags]
internal enum DialogToolActions
{
    None                = 0,
    CopyDetails         = 1 << 0,
    PackTroubleshooting = 1 << 1,
    GitHubIssue         = 1 << 2,
    Discord             = 1 << 3,
    OfficialLauncher    = 1 << 4,
    DiagnosticDefault   = CopyDetails | PackTroubleshooting | GitHubIssue | Discord
}
