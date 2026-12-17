using System.Text;
using System.Text.Json;
using Serilog;
using XIVLauncher.Core;
using XIVLauncher.Settings.Legacy;

namespace XIVLauncher.Settings;

/// <summary>
///     基于 JSON 文件的配置存储, 负责原子写入、损坏隔离与历史版本迁移.
/// </summary>
public sealed class JsonSettingsStore
(
    AppPaths paths
) : ISettingsStore
{
    private static readonly UTF8Encoding Utf8WithoutBom = new(false);

    private static readonly JsonSerializerOptions JSONOptions = CreateJSONOptions();

    private readonly string configPath = paths.ConfigPath;

    private readonly Lock writeLock = new();

    private int               batchDepth;
    private LauncherSettings? pendingBatchSettings;

    public LauncherSettings Settings { get; private set; } = new();

    public string CurrentAccountID
    {
        get => Settings.Account.CurrentAccountID;
        set
        {
            var normalized = value ?? string.Empty;
            if (string.Equals(Settings.Account.CurrentAccountID, normalized, StringComparison.Ordinal))
                return;

            Update(settings => settings.Account.CurrentAccountID = normalized);
        }
    }

    public event EventHandler? SettingsChanged;

    public void Load()
    {
        lock (writeLock)
        {
            if (TryLoad(configPath, out var loaded))
            {
                Settings = loaded;
                return;
            }

            var backupPath = configPath + ".bak";

            if (TryLoad(backupPath, out loaded))
            {
                Settings = loaded;
                Log.Warning("已从备份恢复启动器配置: {BackupPath}", backupPath);
                Save();
                return;
            }

            if (TryLoadLegacy(paths.LegacyConfigPath,          out loaded) ||
                TryLoadLegacy(paths.LegacyConfigPath + ".bak", out loaded))
            {
                Settings = loaded;
                Log.Information("已将历史配置迁移至新结构: {LegacyPath}", paths.LegacyConfigPath);
                Save();
                return;
            }

            Settings = CreateDefault(paths);
        }
    }

    public void Save()
    {
        var shouldNotify = false;

        lock (writeLock)
        {
            if (batchDepth > 0)
                return;

            SaveCore(Settings);
            shouldNotify = true;
        }

        if (shouldNotify)
            SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Update
    (
        Action<LauncherSettings> updater
    )
    {
        ArgumentNullException.ThrowIfNull(updater);

        var shouldNotify = false;

        lock (writeLock)
        {
            var isRootBatch = batchDepth == 0;
            var target      = isRootBatch ?
                                  Clone(Settings) :
                                  pendingBatchSettings!;

            if (isRootBatch)
                pendingBatchSettings = target;

            batchDepth++;
            var isCompleted = false;

            try
            {
                updater(target);
                isCompleted = true;
            }
            finally
            {
                batchDepth--;

                if (isRootBatch)
                {
                    pendingBatchSettings = null;

                    if (isCompleted)
                    {
                        SaveCore(target);
                        Settings     = target;
                        shouldNotify = true;
                    }
                }
            }
        }

        if (shouldNotify)
            SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void SaveCore
    (
        LauncherSettings settingsToSave
    )
    {
        var directoryPath = Path.GetDirectoryName(configPath);
        if (!string.IsNullOrWhiteSpace(directoryPath))
            Directory.CreateDirectory(directoryPath);

        var tempPath   = $"{configPath}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
        var backupPath = configPath + ".bak";
        var json       = JsonSerializer.Serialize(settingsToSave, JSONOptions);

        try
        {
            File.WriteAllText(tempPath, json, Utf8WithoutBom);

            if (File.Exists(configPath))
                File.Replace(tempPath, configPath, backupPath, true);
            else
                File.Move(tempPath, configPath);
        }
        catch
        {
            TryDeleteTempFile(tempPath);
            throw;
        }
    }

    private static LauncherSettings Clone
    (
        LauncherSettings source
    )
    {
        var json = JsonSerializer.Serialize(source, JSONOptions);
        return JsonSerializer.Deserialize<LauncherSettings>(json, JSONOptions) ??
               throw new InvalidOperationException("克隆启动器配置失败");
    }

    private bool TryLoad
    (
        string               sourcePath,
        out LauncherSettings settings
    )
    {
        settings = null!;

        if (!File.Exists(sourcePath))
            return false;

        try
        {
            var json   = File.ReadAllText(sourcePath, Encoding.UTF8);
            var loaded = JsonSerializer.Deserialize<LauncherSettings>(json, JSONOptions);
            if (loaded == null)
                return false;

            settings = Normalize(loaded);
            return true;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "读取启动器配置失败: {ConfigPath}", sourcePath);
            MoveBrokenConfig(sourcePath);
            return false;
        }
    }

    private bool TryLoadLegacy
    (
        string               sourcePath,
        out LauncherSettings settings
    )
    {
        settings = null!;

        if (!File.Exists(sourcePath))
            return false;

        try
        {
            var json   = File.ReadAllText(sourcePath, Encoding.UTF8);
            var legacy = JsonSerializer.Deserialize<LegacyLauncherSettingsV3>(json, JSONOptions);
            if (legacy == null)
                return false;

            settings = LegacySettingsMigrator.Migrate(legacy, paths.RoamingPath);
            return true;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "读取历史启动器配置失败: {ConfigPath}", sourcePath);
            return false;
        }
    }

    private LauncherSettings Normalize
    (
        LauncherSettings settings
    )
    {
        settings.Game.PatchPath = AppPaths.ResolvePatchPath(settings.Game.PatchPath, paths.RoamingPath);
        settings.UI           ??= new();

        if (!Enum.IsDefined(settings.UI.AppearanceMode))
            settings.UI.AppearanceMode = AppearanceMode.Dark;

        if (!Enum.IsDefined(settings.UI.Accent))
            settings.UI.Accent = ThemeAccent.Orange;

        settings.UI.CustomAccentColor = UISettings.TryNormalizeColorCode(settings.UI.CustomAccentColor, out var normalizedCustomColor) ?
                                            normalizedCustomColor :
                                            null;

        if (settings.UI.Accent == ThemeAccent.Custom && settings.UI.CustomAccentColor == null)
            settings.UI.Accent = ThemeAccent.Orange;

        return settings;
    }

    private static LauncherSettings CreateDefault
    (
        AppPaths paths
    ) =>
        new()
        {
            SchemaVersion = LauncherSettings.CURRENT_SCHEMA_VERSION,
            Game = new()
            {
                PatchPath = paths.PatchPath
            }
        };

    private static void MoveBrokenConfig
    (
        string configPath
    )
    {
        if (!File.Exists(configPath))
            return;

        try
        {
            var brokenPath = $"{configPath}.broken-{DateTime.Now:yyyyMMddHHmmssfff}";
            File.Move(configPath, brokenPath);
            Log.Warning("已隔离损坏配置文件: {BrokenPath}", brokenPath);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "隔离损坏配置文件失败: {ConfigPath}", configPath);
        }
    }

    private static void TryDeleteTempFile
    (
        string tempPath
    )
    {
        try
        {
            if (File.Exists(tempPath))
                File.Delete(tempPath);
        }
        catch
        {
            // ignored
        }
    }

    private static JsonSerializerOptions CreateJSONOptions()
    {
        var options = new JsonSerializerOptions
        {
            IncludeFields               = true,
            PropertyNameCaseInsensitive = true,
            WriteIndented               = true
        };

        options.Converters.Add(new DirectoryInfoJsonConverter());
        return options;
    }
}
