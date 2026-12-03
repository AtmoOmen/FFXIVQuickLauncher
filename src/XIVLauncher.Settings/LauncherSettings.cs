using System.Text.Json.Serialization;
using XIVLauncher.Accounts;

namespace XIVLauncher.Settings;

/// <summary>
///     启动器配置根对象, 按职责划分为若干配置节.
/// </summary>
public sealed class LauncherSettings : IAccountSettingsStore
{
    public const int CURRENT_SCHEMA_VERSION = 4;

    public int SchemaVersion { get; set; } = CURRENT_SCHEMA_VERSION;

    public GameSettings Game { get; set; } = new();

    public LoginSettings Login { get; set; } = new();

    public DalamudSettings Dalamud { get; set; } = new();

    public PatchSettings Patch { get; set; } = new();

    public CompanionAppSettings CompanionApp { get; set; } = new();

    public AccountSettings Account { get; set; } = new();

    [JsonPropertyName("Ui")]
    public UISettings UI { get; set; } = new();

    public AdvancedSettings Advanced { get; set; } = new();

    public string CurrentAccountID
    {
        get => Account.CurrentAccountID;
        set => Account.CurrentAccountID = value;
    }
}
