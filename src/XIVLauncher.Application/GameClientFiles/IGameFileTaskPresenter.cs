namespace XIVLauncher.Application.GameClientFiles;

public interface IGameFileTaskPresenter
{
    IGameFileTaskSession CreateSession();

    Task<bool> EnsureGameFilesNotInUseAsync
    (
        DirectoryInfo     gamePath,
        Func<int, string> messageFactory
    );
}
