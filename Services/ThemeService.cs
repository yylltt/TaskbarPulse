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
            res["AppBackgroundBrush"] = new SolidColorBrush(MediaColor.FromRgb(0x20, 0x20, 0x20));
            res["CardBackgroundBrush"] = new SolidColorBrush(MediaColor.FromRgb(0x2B, 0x2B, 0x2B));
            res["CardHoverBrush"] = new SolidColorBrush(MediaColor.FromRgb(0x34, 0x34, 0x34));
            res["BorderSubtleBrush"] = new SolidColorBrush(MediaColor.FromArgb(0x28, 0xFF, 0xFF, 0xFF));
            res["TextPrimaryBrush"] = new SolidColorBrush(MediaColor.FromRgb(0xF3, 0xF3, 0xF3));
            res["TextSecondaryBrush"] = new SolidColorBrush(MediaColor.FromRgb(0xA6, 0xA6, 0xA6));
            res["AccentBrush"] = new SolidColorBrush(MediaColor.FromRgb(0x60, 0xCD, 0xFF));
            res["UploadBrush"] = new SolidColorBrush(MediaColor.FromRgb(0x6C, 0xCB, 0x5F));
            res["DownloadBrush"] = new SolidColorBrush(MediaColor.FromRgb(0x60, 0xCD, 0xFF));
            res["WarnBrush"] = new SolidColorBrush(MediaColor.FromRgb(0xFC, 0xE1, 0x00));
            res["DangerBrush"] = new SolidColorBrush(MediaColor.FromRgb(0xFF, 0x6B, 0x6B));
            res["FloatingBgBrush"] = new SolidColorBrush(MediaColor.FromArgb(0xDF, 0x1E, 0x1E, 0x20));
        }
        else
        {
            res["AppBackgroundBrush"] = new SolidColorBrush(MediaColor.FromRgb(0xF3, 0xF3, 0xF3));
            res["CardBackgroundBrush"] = new SolidColorBrush(MediaColor.FromRgb(0xFF, 0xFF, 0xFF));
            res["CardHoverBrush"] = new SolidColorBrush(MediaColor.FromRgb(0xF7, 0xF7, 0xF7));
            res["BorderSubtleBrush"] = new SolidColorBrush(MediaColor.FromArgb(0x1E, 0x00, 0x00, 0x00));
            res["TextPrimaryBrush"] = new SolidColorBrush(MediaColor.FromRgb(0x1A, 0x1A, 0x1A));
            res["TextSecondaryBrush"] = new SolidColorBrush(MediaColor.FromRgb(0x5E, 0x5E, 0x5E));
            res["AccentBrush"] = new SolidColorBrush(MediaColor.FromRgb(0x00, 0x67, 0xC0));
            res["UploadBrush"] = new SolidColorBrush(MediaColor.FromRgb(0x0F, 0x7B, 0x0F));
            res["DownloadBrush"] = new SolidColorBrush(MediaColor.FromRgb(0x00, 0x67, 0xC0));
            res["WarnBrush"] = new SolidColorBrush(MediaColor.FromRgb(0xC1, 0x6A, 0x00));
            res["DangerBrush"] = new SolidColorBrush(MediaColor.FromRgb(0xC4, 0x2B, 0x1C));
            res["FloatingBgBrush"] = new SolidColorBrush(MediaColor.FromArgb(0xEB, 0xFA, 0xFA, 0xFC));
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
