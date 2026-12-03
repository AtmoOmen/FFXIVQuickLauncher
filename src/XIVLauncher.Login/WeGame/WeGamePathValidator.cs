using System.Text.Json;

namespace XIVLauncher.Login.WeGame;

public static class WeGamePathValidator
{
    public const int FFXIV_WE_GAME_GAME_ID = 2000340;

    public static bool IsValidSdologinDir(string? sdologinDir)
    {
        if (string.IsNullOrWhiteSpace(sdologinDir))
            return false;

        if (!Directory.Exists(sdologinDir))
            return false;

        if (!File.Exists(Path.Combine(sdologinDir, "sdologin.exe")))
            return false;

        try
        {
            var root = Path.GetFullPath(Path.Combine(sdologinDir, "..", ".."));
            return IsValidGameRoot(root);
        }
        catch
        {
            return false;
        }
    }

    public static bool IsValidGameRoot(string? root)
    {
        if (string.IsNullOrWhiteSpace(root))
            return false;

        if (!File.Exists(Path.Combine(root, "game", "ffxiv_dx11.exe")))
            return false;

        var marker = Path.Combine(root, "rail_files", "rail_game_identify.json");
        if (!File.Exists(marker))
            return false;

        try
        {
            using var json = JsonDocument.Parse(File.ReadAllText(marker));

            return json.RootElement.TryGetProperty("game_id", out var gameId) && gameId.TryGetInt32(out var value) && value == FFXIV_WE_GAME_GAME_ID;
        }
        catch
        {
            return false;
        }
    }

    public static string DeriveSdologinDir(string gameRoot) =>
        Path.Combine(gameRoot, "sdo", "sdologin");
}
