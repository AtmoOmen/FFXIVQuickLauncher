namespace XIVLauncher.Application.Update;

public interface IUpdatePresenter
{
    void SetStatus(string message);

    void ReportProgress(int percentage);

    Task ShowChangelogAsync(string version, string? markdown);

    Task ShowUpdateErrorAsync(string detailMessage, string hintMessage);

    Task<bool> ConfirmSkipUpdateAsync();
}
