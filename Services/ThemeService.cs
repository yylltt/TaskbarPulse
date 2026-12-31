using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using TaskbarPulse.Models;
using MediaColor = System.Windows.Media.Color;

namespace TaskbarPulse.Services;

/// <summary>
/// 主题服务：自动检测 Windows 深/浅色模式并动态切换 WPF 资源与 DWM 窗口外观
/// </summary>
public class ThemeService
{
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWCP_ROUND = 2;

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public bool IsDarkTheme { get; private set; }
    public bool IsTaskbarDark { get; private set; }

    public event Action<bool, bool>? ThemeChanged;

    private ThemePreference _preference = ThemePreference.System;

    public ThemeService()
    {
        SystemEvents.UserPreferenceChanged += OnSystemPreferenceChanged;
    }

    public void ApplyPreference(ThemePreference preference)
    {
        _preference = preference;
        Refresh();
    }

    public void Refresh()
    {
        var systemAppsDark = ReadRegistryLightTheme("AppsUseLightTheme") == 0;
        var systemTaskbarDark = ReadRegistryLightTheme("SystemUsesLightTheme") == 0;

        IsDarkTheme = _preference switch
        {
            ThemePreference.Dark => true,
            ThemePreference.Light => false,
            _ => systemAppsDark
        };

        IsTaskbarDark = _preference switch
        {
            ThemePreference.Dark => true,
            ThemePreference.Light => false,
            _ => systemTaskbarDark
        };

        ApplyResourceBrushes(IsDarkTheme);

        // 更新所有已打开窗口的 DWM 标题栏深色模式
        if (System.Windows.Application.Current != null)
        {
            foreach (Window win in System.Windows.Application.Current.Windows)
            {
                ApplyWindowChrome(win, IsDarkTheme);
            }
        }

        ThemeChanged?.Invoke(IsDarkTheme, IsTaskbarDark);
    }

    public static void ApplyWindowChrome(Window window, bool isDark)
    {
        // 透明无边框窗口（如任务栏/悬浮窗监控栏）绝不调用 DWM 圆角，否则 Win11 会强行绘制系统灰边框
        if (window.WindowStyle == WindowStyle.None || window.AllowsTransparency) return;

        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;

        int darkValue = isDark ? 1 : 0;
        _ = DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref darkValue, sizeof(int));

        int cornerPref = DWMWCP_ROUND;
        _ = DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerPref, sizeof(int));
    }

    private static void ApplyResourceBrushes(bool isDark)
    {
        var res = System.Windows.Application.Current?.Resources;
        if (res == null) return;

        if (isDark)
        {
            res["AppBackgroundBrush"] = new SolidColorBrush(MediaColor.FromRgb(0x1C, 0x1C, 0x1E));
            res["CardBackgroundBrush"] = new SolidColorBrush(MediaColor.FromRgb(0x26, 0x26, 0x29));
            res["CardHoverBrush"] = new SolidColorBrush(MediaColor.FromRgb(0x32, 0x32, 0x36));
            res["ControlBgBrush"] = new SolidColorBrush(MediaColor.FromRgb(0x2E, 0x2E, 0x32));
            res["ControlHoverBrush"] = new SolidColorBrush(MediaColor.FromRgb(0x3A, 0x3A, 0x40));
            res["BorderSubtleBrush"] = new SolidColorBrush(MediaColor.FromArgb(0x24, 0xFF, 0xFF, 0xFF));
            res["DividerBrush"] = new SolidColorBrush(MediaColor.FromArgb(0x1E, 0xFF, 0xFF, 0xFF));
            res["TextPrimaryBrush"] = new SolidColorBrush(MediaColor.FromRgb(0xF5, 0xF5, 0xF7));
            res["TextSecondaryBrush"] = new SolidColorBrush(MediaColor.FromRgb(0x9A, 0x9A, 0xA2));
            res["AccentBrush"] = new SolidColorBrush(MediaColor.FromRgb(0x60, 0xCD, 0xFF));
            res["UploadBrush"] = new SolidColorBrush(MediaColor.FromRgb(0x4A, 0xDE, 0x80));
            res["DownloadBrush"] = new SolidColorBrush(MediaColor.FromRgb(0x38, 0xBD, 0xF8));
            res["WarnBrush"] = new SolidColorBrush(MediaColor.FromRgb(0xFB, 0xBF, 0x24));
            res["DangerBrush"] = new SolidColorBrush(MediaColor.FromRgb(0xF8, 0x71, 0x71));
            res["FloatingBgBrush"] = new SolidColorBrush(MediaColor.FromArgb(0xE6, 0x18, 0x18, 0x1C));
            res["FloatingBorderBrush"] = new SolidColorBrush(MediaColor.FromArgb(0x30, 0xFF, 0xFF, 0xFF));
            res["FpsGoodBgBrush"] = new SolidColorBrush(MediaColor.FromArgb(0x24, 0x4A, 0xDE, 0x80));
            res["FpsWarnBgBrush"] = new SolidColorBrush(MediaColor.FromArgb(0x24, 0xFB, 0xBF, 0x24));
            res["FpsBadBgBrush"] = new SolidColorBrush(MediaColor.FromArgb(0x26, 0xF8, 0x71, 0x71));
            res["FpsIdleBgBrush"] = new SolidColorBrush(MediaColor.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
        }
        else
        {
            res["AppBackgroundBrush"] = new SolidColorBrush(MediaColor.FromRgb(0xF4, 0xF5, 0xF7));
            res["CardBackgroundBrush"] = new SolidColorBrush(MediaColor.FromRgb(0xFF, 0xFF, 0xFF));
            res["CardHoverBrush"] = new SolidColorBrush(MediaColor.FromRgb(0xF2, 0xF3, 0xF6));
            res["ControlBgBrush"] = new SolidColorBrush(MediaColor.FromRgb(0xF7, 0xF8, 0xFA));
            res["ControlHoverBrush"] = new SolidColorBrush(MediaColor.FromRgb(0xEC, 0xEE, 0xF2));
            res["BorderSubtleBrush"] = new SolidColorBrush(MediaColor.FromArgb(0x1C, 0x00, 0x00, 0x00));
            res["DividerBrush"] = new SolidColorBrush(MediaColor.FromArgb(0x18, 0x00, 0x00, 0x00));
            res["TextPrimaryBrush"] = new SolidColorBrush(MediaColor.FromRgb(0x18, 0x18, 0x1B));
            res["TextSecondaryBrush"] = new SolidColorBrush(MediaColor.FromRgb(0x63, 0x66, 0x6F));
            res["AccentBrush"] = new SolidColorBrush(MediaColor.FromRgb(0x00, 0x67, 0xC0));
            res["UploadBrush"] = new SolidColorBrush(MediaColor.FromRgb(0x15, 0x80, 0x3D));
            res["DownloadBrush"] = new SolidColorBrush(MediaColor.FromRgb(0x02, 0x84, 0xC7));
            res["WarnBrush"] = new SolidColorBrush(MediaColor.FromRgb(0xB4, 0x53, 0x09));
            res["DangerBrush"] = new SolidColorBrush(MediaColor.FromRgb(0xDC, 0x26, 0x26));
            res["FloatingBgBrush"] = new SolidColorBrush(MediaColor.FromArgb(0xEE, 0xFA, 0xFA, 0xFC));
            res["FloatingBorderBrush"] = new SolidColorBrush(MediaColor.FromArgb(0x22, 0x00, 0x00, 0x00));
            res["FpsGoodBgBrush"] = new SolidColorBrush(MediaColor.FromArgb(0x1E, 0x15, 0x80, 0x3D));
            res["FpsWarnBgBrush"] = new SolidColorBrush(MediaColor.FromArgb(0x1E, 0xB4, 0x53, 0x09));
            res["FpsBadBgBrush"] = new SolidColorBrush(MediaColor.FromArgb(0x1E, 0xDC, 0x26, 0x26));
            res["FpsIdleBgBrush"] = new SolidColorBrush(MediaColor.FromArgb(0x0E, 0x00, 0x00, 0x00));
        }
    }

    private static int ReadRegistryLightTheme(string valueName)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue(valueName) is int v) return v;
        }
        catch { }
        return 1;
    }

    private void OnSystemPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category == UserPreferenceCategory.General && _preference == ThemePreference.System)
        {
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(Refresh);
        }
    }

    public void Dispose()
    {
        SystemEvents.UserPreferenceChanged -= OnSystemPreferenceChanged;
    }
}
