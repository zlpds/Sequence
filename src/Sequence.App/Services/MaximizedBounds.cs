using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Sequence.App.Services;

public static class MaximizedBounds
{
    private const int GetMinMaxInfo = 0x0024;
    private const uint NearestMonitor = 2;
    private const uint GetAutoHideBarOnEdge = 11;
    private const int AutoHidePeek = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint(int X, int Y)
    {
        public int X = X;
        public int Y = Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public NativePoint Reserved;
        public NativePoint MaxSize;
        public NativePoint MaxPosition;
        public NativePoint MinTrackSize;
        public NativePoint MaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AppBarData
    {
        public int Size;
        public IntPtr Window;
        public uint CallbackMessage;
        public uint Edge;
        public NativeRect Bounds;
        public IntPtr Param;
    }

    public static void Attach(Window Window)
    {
        HwndSource.FromHwnd(new WindowInteropHelper(Window).Handle)?.AddHook(Hook);
    }

    private static IntPtr Hook(IntPtr Handle, int Message, IntPtr WParam, IntPtr LParam, ref bool Handled)
    {
        MonitorInfo Info = new() { Size = Marshal.SizeOf<MonitorInfo>() };
        if (Message != GetMinMaxInfo || !GetMonitorInfo(MonitorFromWindow(Handle, NearestMonitor), ref Info))
        {
            return IntPtr.Zero;
        }

        NativeRect Work = Info.Work;
        for (uint Edge = 0; Edge < 4; Edge++)
        {
            AppBarData Bar = new() { Size = Marshal.SizeOf<AppBarData>(), Edge = Edge, Bounds = Info.Monitor };
            if (SHAppBarMessage(GetAutoHideBarOnEdge, ref Bar) == IntPtr.Zero)
            {
                continue;
            }

            Work.Left += Edge == 0 ? AutoHidePeek : 0;
            Work.Top += Edge == 1 ? AutoHidePeek : 0;
            Work.Right -= Edge == 2 ? AutoHidePeek : 0;
            Work.Bottom -= Edge == 3 ? AutoHidePeek : 0;
        }

        MinMaxInfo Limits = Marshal.PtrToStructure<MinMaxInfo>(LParam);
        Limits.MaxPosition = new(Work.Left - Info.Monitor.Left, Work.Top - Info.Monitor.Top);
        Limits.MaxSize = new(Work.Right - Work.Left, Work.Bottom - Work.Top);
        Marshal.StructureToPtr(Limits, LParam, false);
        return IntPtr.Zero;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr Window, uint Flags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr Monitor, ref MonitorInfo Info);

    [DllImport("shell32.dll")]
    private static extern IntPtr SHAppBarMessage(uint Message, ref AppBarData Data);
}
