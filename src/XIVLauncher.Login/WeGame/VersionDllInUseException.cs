namespace XIVLauncher.Login.WeGame;

internal sealed class VersionDllInUseException
(
    string    destinationPath,
    Exception innerException
)
    : Exception($"version.dll 正在被占用: {destinationPath}", innerException);
