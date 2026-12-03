namespace XIVLauncher.Settings;

public interface ISettingsStore
{
    LauncherSettings Settings { get; }

    event EventHandler? SettingsChanged;

    void Load();

    void Save();

    void Update
    (
        Action<LauncherSettings> updater
    );
}
