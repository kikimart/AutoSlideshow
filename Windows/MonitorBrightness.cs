using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace AutoSlideshow.Desktop;

internal sealed class MonitorBrightness : IDisposable
{
    private nint monitor;
    private uint original;
    private uint target;

    public bool Apply(Window window, int percent)
    {
        if (monitor != 0)
            return true;
        var logical = MonitorFromWindow(new WindowInteropHelper(window).Handle, 2);
        if (logical == 0 || !GetNumberOfPhysicalMonitorsFromHMONITOR(logical, out var count) || count != 1)
            return false;
        var devices = new PhysicalMonitor[count];
        if (!GetPhysicalMonitorsFromHMONITOR(logical, count, devices))
            return false;
        var handle = devices[0].Handle;
        if (GetMonitorBrightness(handle, out var minimum, out original, out var maximum) && maximum > minimum)
        {
            target = minimum + (uint)Math.Round((maximum - minimum) * percent / 100d);
            if (SetMonitorBrightness(handle, target))
            {
                monitor = handle;
                return true;
            }
        }
        DestroyPhysicalMonitor(handle);
        return false;
    }

    public void Dispose()
    {
        if (monitor == 0)
            return;
        var handle = monitor;
        monitor = 0;
        try
        {
            if (GetMonitorBrightness(handle, out _, out var actual, out _) && actual == target)
                SetMonitorBrightness(handle, original);
        }
        finally { DestroyPhysicalMonitor(handle); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PhysicalMonitor
    {
        public nint Handle;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string Description;
    }

    [DllImport("user32.dll")]
    private static extern nint MonitorFromWindow(nint window, uint flags);

    [DllImport("dxva2.dll")]
    private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(nint handle, out uint count);

    [DllImport("dxva2.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetPhysicalMonitorsFromHMONITOR(nint handle, uint count, [Out] PhysicalMonitor[] monitors);

    [DllImport("dxva2.dll")]
    private static extern bool GetMonitorBrightness(nint handle, out uint minimum, out uint current, out uint maximum);

    [DllImport("dxva2.dll")]
    private static extern bool SetMonitorBrightness(nint handle, uint brightness);

    [DllImport("dxva2.dll")]
    private static extern bool DestroyPhysicalMonitor(nint handle);
}