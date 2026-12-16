using System.Text.Json.Serialization;

namespace XIVLauncher.Game.CompanionApp;

public sealed class CompanionAppEntry
{
    public bool IsEnabled { get; set; }

    public CompanionAppConfiguration CompanionApp { get; set; } = new();

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public CompanionAppConfiguration? Addon
    {
        get => null;
        set
        {
            if (value != null)
                CompanionApp = value;
        }
    }
}
