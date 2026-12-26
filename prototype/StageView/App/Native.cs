using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using StageView.Core;

namespace StageView.App;

internal sealed record Monitor(IntPtr Handle, Box Bounds, string Device, bool Primary)
{
    public override string ToString() => $"{Device.TrimStart('\\', '.')}  {Bounds.W}×{Bounds.H}{(Primary ? "(メイン)" : "")}";
}

internal static class Native
{
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEX { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice; }
    private delegate bool MonitorProc(IntPtr m, IntPtr dc, ref RECT r, IntPtr data);

    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorProc cb, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfoW(IntPtr m, ref MONITORINFOEX mi);
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool SetWindowDisplayAffinity(IntPtr h, uint a);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("kernel32.dll")] private static extern bool QueryPerformanceCounter(out long v);
    [DllImport("kernel32.dll")] private static extern bool QueryPerformanceFrequency(out long v);

    [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr h, int id, uint mod, uint vk);
    [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr h, int id);

    public const uint WDA_EXCLUDEFROMCAPTURE = 0x11;

    /// <summary>取り込み画像の時刻(SystemRelativeTime)と同じ物差しの現在時刻(100ナノ秒単位)。</summary>
    public static long NowTicks()
    {
        QueryPerformanceCounter(out var v); QueryPerformanceFrequency(out var f);
        return (long)((decimal)v * 10_000_000 / f);
    }

    public static List<Monitor> Monitors()
    {
        var list = new List<Monitor>();
        MonitorProc cb = (IntPtr m, IntPtr dc, ref RECT r, IntPtr d) =>
        {
            var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (GetMonitorInfoW(m, ref mi))
                list.Add(new Monitor(m, new Box(mi.rcMonitor.L, mi.rcMonitor.T, mi.rcMonitor.R - mi.rcMonitor.L, mi.rcMonitor.B - mi.rcMonitor.T), mi.szDevice, (mi.dwFlags & 1) != 0));
            return true;
        };
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, cb, IntPtr.Zero);
        GC.KeepAlive(cb);
        return list;
    }
}
