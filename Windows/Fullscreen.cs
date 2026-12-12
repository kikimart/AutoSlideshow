using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace AutoSlideshow.Desktop;

internal static partial class Fullscreen
{
    private const uint Continuous = 0x80000000;
    private const uint DisplayRequired = 0x00000002;

    public static void Enter(Window window, bool keepDisplayAwake = true)
    {
        var handle = new WindowInteropHelper(window).Handle;
        var monitor = MonitorFromWindow(handle, 2);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        var hasMonitor = GetMonitorInfo(monitor, ref info) != 0;
        window.WindowState = WindowState.Normal;
        window.WindowStyle = WindowStyle.None;
        window.ResizeMode = ResizeMode.NoResize;
        window.Topmost = true;

        if (hasMonitor)
        {
            var bounds = info.Monitor;
            SetWindowPos(handle, new nint(-1), bounds.Left, bounds.Top,
                bounds.Right - bounds.Left, bounds.Bottom - bounds.Top, 0x0040);
        }
        else
        {
            window.WindowState = WindowState.Maximized;
        }

        if (keepDisplayAwake)
            SetThreadExecutionState(Continuous | DisplayRequired);
    }

    public static void Leave(Window window, Rect bounds)
    {
        AllowDisplaySleep();
        window.Topmost = false;
        window.WindowState = WindowState.Normal;
        window.WindowStyle = WindowStyle.SingleBorderWindow;
        window.ResizeMode = ResizeMode.CanResize;
        window.Left = bounds.Left;
        window.Top = bounds.Top;
        window.Width = bounds.Width;
        window.Height = bounds.Height;
    }

    public static void AllowDisplaySleep() => SetThreadExecutionState(Continuous);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect WorkArea;
        public uint Flags;
    }

    [LibraryImport("user32.dll")]
    private static partial nint MonitorFromWindow(nint window, uint flags);

    [LibraryImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    private static partial int GetMonitorInfo(nint monitor, ref MonitorInfo info);

    [LibraryImport("user32.dll")]
    private static partial int SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);

    [LibraryImport("kernel32.dll")]
    private static partial uint SetThreadExecutionState(uint flags);
}
