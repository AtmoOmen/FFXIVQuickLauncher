using System.Windows.Threading;
using XIVLauncher.Accounts.Cred;

namespace XIVLauncher.Startup;

public class StartupContext
{
    public Dispatcher           Dispatcher            { get; set; } = null!;
    public bool                 IsRestartingForUpdate { get; set; }
    public CredTypeApplyResult? CredTypeApplyResult   { get; set; }
}
