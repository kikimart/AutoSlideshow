using System.Windows;

namespace AutoSlideshow.Desktop;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var option = e.Args.FirstOrDefault()?.Split(':')[0].ToLowerInvariant();
        if (option is "/p" or "-p")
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
