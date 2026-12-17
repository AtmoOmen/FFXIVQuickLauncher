using System.Diagnostics;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Extensions.DependencyInjection;
using Serilog;
using XIVLauncher.Startup;
using XIVLauncher.Themes;
using XIVLauncher.Windows.Dialogs;
using XIVLauncher.Windows.Main;
using XIVLauncher.Windows.Services;

namespace XIVLauncher;

public partial class App
{
    private StartupHost? startupHost;
    private MainWindow?  mainWindow;

    private bool isUseFullExceptionHandler;

    public App()
    {
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        Timeline.DesiredFrameRateProperty.OverrideMetadata(typeof(Timeline), new(60));

        try
        {
            AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
            TaskScheduler.UnobservedTaskException      += OnUnobservedTaskException;
        }
        catch
        {
            // ignored
        }
    }

    private async void App_OnStartup
    (
        object           sender,
        StartupEventArgs e
    )
    {
        try
        {
            ThemeManager.Apply();

            startupHost = new(Dispatcher);

            try
            {
                await startupHost.RunAsync();

                if (startupHost.Context.IsRestartingForUpdate)
                {
                    Shutdown();

                    return;
                }

                await OnStartupCompletedAsync();
            }
            catch (Exception ex)
            {
                Log.Error(ex, "启动流程失败");
                MessageBox.Show($"启动失败: {ex.Message}", "XIVLauncher 错误", MessageBoxButton.OK, MessageBoxImage.Error);
                Environment.Exit(-1);
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "早期启动流程失败");
            Environment.Exit(-1);
        }
    }

    private async Task OnStartupCompletedAsync()
    {
        isUseFullExceptionHandler = true;

        mainWindow = startupHost!.CreateMainWindow();
        MainWindow = mainWindow;

        await mainWindow.InitializeAsync();
    }

    protected override void OnExit
    (
        ExitEventArgs e
    )
    {
        ThemeManager.Shutdown();
        base.OnExit(e);
    }

    private void OnUnobservedTaskException
    (
        object?                          sender,
        UnobservedTaskExceptionEventArgs e
    )
    {
        if (e.Observed)
            return;

        OnUnhandledException(sender, new UnhandledExceptionEventArgs(e.Exception, true));
    }

    private void OnUnhandledException
    (
        object?                     sender,
        UnhandledExceptionEventArgs e
    ) =>
        Dispatcher.Invoke
        (() =>
            {
                var exception = (Exception)e.ExceptionObject;

                Log.Error(exception, "未处理的异常");

                if (isUseFullExceptionHandler)
                {
                    var dialogService = startupHost!.Services.GetRequiredService<DialogService>();
                    var choice        = dialogService.ShowFatalExceptionChoice(exception, "未处理");
                    Log.CloseAndFlush();

                    if (choice == FatalExceptionChoice.Restart)
                    {
                        var startInfo = new ProcessStartInfo(Environment.ProcessPath ?? throw new InvalidOperationException("无法获取当前进程路径"))
                        {
                            UseShellExecute = true
                        };

                        foreach (var argument in Environment.GetCommandLineArgs().Skip(1))
                            startInfo.ArgumentList.Add(argument);

                        Process.Start(startInfo);
                    }
                }
                else
                {
                    MessageBox.Show
                    (
                        $"发生未处理的异常\n\n{exception.StackTrace}",
                        "XIVLauncher 错误",
                        MessageBoxButton.OK,
                        MessageBoxImage.Error
                    );
                }

                Environment.Exit(-1);
            }
        );
}
