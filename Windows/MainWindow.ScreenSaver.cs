using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;

namespace AutoSlideshow.Desktop;

public partial class MainWindow
{
    private readonly bool screenSaver;
    private readonly bool configureOnly;
    private Point? saverPointer;

    internal MainWindow(bool screenSaver, bool configureOnly) : this()
    {
        this.screenSaver = screenSaver;
        this.configureOnly = configureOnly;
        if (screenSaver)
        {
            ShowInTaskbar = false;
            Cursor = Cursors.None;
            WindowStyle = WindowStyle.None;
            Background = System.Windows.Media.Brushes.Black;
            Settings.Visibility = Visibility.Collapsed;
            Player.Visibility = Visibility.Visible;
            PlayerControls.Visibility = Visibility.Collapsed;
            OpenSettingsButton.Visibility = Visibility.Collapsed;
            PreviewMouseDown += (_, _) => Close();
            PreviewMouseWheel += (_, _) => Close();
            PreviewTouchDown += (_, _) => Close();
            PreviewStylusDown += (_, _) => Close();
            PreviewMouseMove += (_, e) =>
            {
                var point = e.GetPosition(this);
                if (saverPointer is { } original && (point - original).Length >= 4)
                    Close();
                else if (saverPointer is null)
                    saverPointer = point;
            };
        }
    }

    private void ConfigureScreenSaver(object sender, RoutedEventArgs e)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "AutoSlideshow.scr");
        if (!File.Exists(path))
        {
            SettingsStatus.Text = "AutoSlideshow.scr が見つかりません。";
            return;
        }
        try
        {
            var process = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "rundll32.exe"));
            process.ArgumentList.Add("desk.cpl,InstallScreenSaver");
            process.ArgumentList.Add(path);
            Process.Start(process)?.Dispose();
        }
        catch (Win32Exception)
        {
            SettingsStatus.Text = "Windowsのスクリーンセーバー設定を開けません。";
        }
    }
}