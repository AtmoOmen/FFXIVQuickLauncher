namespace XIVLauncher.Windows.Services;

internal interface IExternalLaunchService
{
    void OpenURL(string url);

    void OpenPath(string path);
}
