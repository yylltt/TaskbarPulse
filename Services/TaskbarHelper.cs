using System.Runtime.InteropServices;

namespace TaskbarPulse.Services;

/// <summary>
/// Win32 任务栏定位、全屏检测与无焦点置顶辅助类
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
    /// 获取任务栏与右侧托盘区域矩形（物理像素）
    /// </summary>
    public static bool TryGetTaskbarBounds(out RECT taskbarRect, out RECT trayNotifyRect)
    {
        taskbarRect = default;
        trayNotifyRect = default;

        IntPtr taskbarHwnd = FindWindow("Shell_TrayWnd", null);
        if (taskbarHwnd == IntPtr.Zero) return false;
        if (!GetWindowRect(taskbarHwnd, out taskbarRect)) return false;

        IntPtr trayHwnd = FindWindowEx(taskbarHwnd, IntPtr.Zero, "TrayNotifyWnd", null);
        if (trayHwnd != IntPtr.Zero && GetWindowRect(trayHwnd, out trayNotifyRect))
        {
            return true;
        }

        // 兜底：若未找到 TrayNotifyWnd，取任务栏右侧 220px
        trayNotifyRect = new RECT
        {
            Left = taskbarRect.Right - 220,
            Top = taskbarRect.Top,
            Right = taskbarRect.Right,
            Bottom = taskbarRect.Bottom
        };
        return true;
    }

    /// <summary>
    /// 检测主显示器当前是否有全屏应用（排除桌面、任务栏和本程序自身）
    /// </summary>
    public static bool IsForegroundFullscreen(IntPtr selfHwnd)
    {
        IntPtr fg = GetForegroundWindow();
        if (fg == IntPtr.Zero || fg == selfHwnd) return false;

        IntPtr desktop = GetDesktopWindow();
        IntPtr shell = GetShellWindow();
        IntPtr taskbar = FindWindow("Shell_TrayWnd", null);
        if (fg == desktop || fg == shell || fg == taskbar) return false;

        // 排除 WorkerW / Progman（桌面壁纸层）
        var sb = new System.Text.StringBuilder(64);
        _ = GetClassName(fg, sb, sb.Capacity);
        var cls = sb.ToString();
        if (cls is "WorkerW" or "Progman" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd")
            return false;

        if (!GetWindowRect(fg, out RECT fgRect)) return false;

        var screen = System.Windows.Forms.Screen.PrimaryScreen?.Bounds;
        if (screen == null) return false;

        return fgRect.Left <= screen.Value.Left &&
               fgRect.Top <= screen.Value.Top &&
               fgRect.Right >= screen.Value.Right &&
               fgRect.Bottom >= screen.Value.Bottom;
    }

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
