using System.Runtime.InteropServices;

namespace TaskbarPulse.Services;

/// <summary>
/// 单个显示器的任务栏几何与 DPI 信息
/// </summary>
public sealed class TaskbarInfo
{
    public IntPtr Hwnd { get; init; }
    public bool IsPrimary { get; init; }
    public TaskbarHelper.RECT TaskbarRect { get; init; }
    /// <summary>任务栏右侧可用锚点 X（物理像素，监控栏右边缘将对齐到此位置左侧）</summary>
    public int AnchorRightX { get; init; }
    public TaskbarHelper.RECT MonitorRect { get; init; }
    public double DpiScaleX { get; init; } = 1.0;
    public double DpiScaleY { get; init; } = 1.0;
}

/// <summary>
/// Win32 多显示器任务栏枚举、定位、全屏检测与右键菜单激活辅助类
/// </summary>
public static class TaskbarHelper
{
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_NOACTIVATE = 0x08000000;

    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private const uint MONITOR_DEFAULTTONEAREST = 2;

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;

        public int Width => Right - Left;
        public int Height => Bottom - Top;
    }

    public static void ConfigureAsOverlayToolWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        int exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
        exStyle |= WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
        _ = SetWindowLong(hwnd, GWL_EXSTYLE, exStyle);
    }

    public static void KeepTopMostNoActivate(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        _ = SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
    }

    /// <summary>
    /// 弹出右键菜单前激活窗口，确保点击屏幕任意位置可以正常关闭菜单
    /// </summary>
    public static void ActivateForContextMenu(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        _ = SetForegroundWindow(hwnd);
    }

    /// <summary>
    /// 枚举所有显示器的任务栏（主屏 Shell_TrayWnd + 所有副屏 Shell_SecondaryTrayWnd）
    /// </summary>
    public static List<TaskbarInfo> GetAllTaskbars()
    {
        var list = new List<TaskbarInfo>();

        // 1. 主屏任务栏
        IntPtr primaryHwnd = FindWindow("Shell_TrayWnd", null);
        if (primaryHwnd != IntPtr.Zero && IsWindowVisible(primaryHwnd))
        {
            var info = BuildTaskbarInfo(primaryHwnd, isPrimary: true);
            if (info != null) list.Add(info);
        }

        // 2. 所有副屏任务栏
        _ = EnumWindows((hwnd, _) =>
        {
            if (hwnd == primaryHwnd || !IsWindowVisible(hwnd)) return true;

            var sb = new System.Text.StringBuilder(64);
            _ = GetClassName(hwnd, sb, sb.Capacity);
            if (sb.ToString() == "Shell_SecondaryTrayWnd")
            {
                var info = BuildTaskbarInfo(hwnd, isPrimary: false);
                if (info != null) list.Add(info);
            }
            return true;
        }, IntPtr.Zero);

        return list;
    }

    public static TaskbarInfo? RefreshTaskbarInfo(IntPtr taskbarHwnd, bool isPrimary)
    {
        if (taskbarHwnd == IntPtr.Zero || !IsWindow(taskbarHwnd)) return null;
        return BuildTaskbarInfo(taskbarHwnd, isPrimary);
    }

    private static TaskbarInfo? BuildTaskbarInfo(IntPtr taskbarHwnd, bool isPrimary)
    {
        if (!GetWindowRect(taskbarHwnd, out RECT tbRect)) return null;
        if (tbRect.Width <= 0 || tbRect.Height <= 0) return null;

        // 获取所在显示器矩形和 DPI
        IntPtr hMon = MonitorFromWindow(taskbarHwnd, MONITOR_DEFAULTTONEAREST);
        RECT monRect = tbRect;
        if (hMon != IntPtr.Zero)
        {
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (GetMonitorInfo(hMon, ref mi))
                monRect = mi.rcMonitor;
        }

        double scaleX = 1.0, scaleY = 1.0;
        if (hMon != IntPtr.Zero && GetDpiForMonitor(hMon, 0, out uint dpiX, out uint dpiY) == 0)
        {
            if (dpiX >= 96) scaleX = dpiX / 96.0;
            if (dpiY >= 96) scaleY = dpiY / 96.0;
        }

        // 计算右侧锚点 X（主屏在 TrayNotifyWnd 左侧，副屏在 ClockButton 或右侧时钟区左侧）
        int anchorRightX;
        if (isPrimary)
        {
            IntPtr trayHwnd = FindWindowEx(taskbarHwnd, IntPtr.Zero, "TrayNotifyWnd", null);
            if (trayHwnd != IntPtr.Zero && GetWindowRect(trayHwnd, out RECT trayRect) && trayRect.Left > tbRect.Left)
                anchorRightX = trayRect.Left;
            else
                anchorRightX = tbRect.Right - (int)(220 * scaleX);
        }
        else
        {
            IntPtr clockHwnd = FindWindowEx(taskbarHwnd, IntPtr.Zero, "ClockButton", null);
            if (clockHwnd != IntPtr.Zero && GetWindowRect(clockHwnd, out RECT clockRect) && clockRect.Left > tbRect.Left)
                anchorRightX = clockRect.Left;
            else
                anchorRightX = tbRect.Right - (int)(92 * scaleX);
        }

        return new TaskbarInfo
        {
            Hwnd = taskbarHwnd,
            IsPrimary = isPrimary,
            TaskbarRect = tbRect,
            AnchorRightX = anchorRightX,
            MonitorRect = monRect,
            DpiScaleX = scaleX,
            DpiScaleY = scaleY
        };
    }

    /// <summary>
    /// 检测指定显示器上是否有全屏应用（主屏全屏不影响副屏任务栏显示）
    /// </summary>
    public static bool IsMonitorFullscreen(IntPtr selfHwnd, RECT monitorRect)
    {
        IntPtr fg = GetForegroundWindow();
        if (fg == IntPtr.Zero || fg == selfHwnd) return false;

        IntPtr desktop = GetDesktopWindow();
        IntPtr shell = GetShellWindow();
        if (fg == desktop || fg == shell) return false;

        var sb = new System.Text.StringBuilder(64);
        _ = GetClassName(fg, sb, sb.Capacity);
        var cls = sb.ToString();
        if (cls is "WorkerW" or "Progman" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd")
            return false;

        if (!GetWindowRect(fg, out RECT fgRect)) return false;

        return fgRect.Left <= monitorRect.Left &&
               fgRect.Top <= monitorRect.Top &&
               fgRect.Right >= monitorRect.Right &&
               fgRect.Bottom >= monitorRect.Bottom;
    }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string lpClassName, string? lpWindowName);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr hwndParent, IntPtr hwndChildAfter, string lpszClass, string? lpszWindow);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern IntPtr GetDesktopWindow();

    [DllImport("user32.dll")]
    private static extern IntPtr GetShellWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
}
