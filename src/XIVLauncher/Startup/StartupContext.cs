using XIVLauncher.Accounts.Cred;

namespace XIVLauncher.Startup;

public class StartupContext
{
    public bool                 IsRestartingForUpdate { get; set; }
    public CredTypeApplyResult? CredTypeApplyResult   { get; set; }
}
