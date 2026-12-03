namespace XIVLauncher.Windows.Services;

internal interface IUIDispatcher
{
    bool CheckAccess();

    void Invoke(Action action);

    Task InvokeAsync(Action action);
}
