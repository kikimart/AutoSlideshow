using System.Threading;
using System.Windows;

namespace AutoSlideshow.Desktop;

public partial class App : Application
{
    private Mutex? instance;

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            base.OnExit(e);
        }
        finally
        {
            instance?.Dispose();
        }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var option = e.Args.FirstOrDefault()?.Split(':')[0].ToLowerInvariant();
        if (option is "/p" or "-p")
        {
            Shutdown();
            return;
        }
        instance = new Mutex(false, @"Local\AutoSlideshow.8e983ca5-0fe1-4fc0-b30f-46e89118ca7a", out var firstInstance);
        if (!firstInstance)
        {
            Shutdown();
            return;
        }

        var screenSaver = option is "/s" or "-s";
        var configure = option is "/c" or "-c" ||
            (!screenSaver && string.Equals(System.IO.Path.GetExtension(Environment.ProcessPath), ".scr", StringComparison.OrdinalIgnoreCase));
        MainWindow = new MainWindow(screenSaver, configure);
        MainWindow.Show();
    }
}
