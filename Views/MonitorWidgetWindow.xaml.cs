using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using TaskbarPulse.Models;
using TaskbarPulse.Services;
using MediaColor = System.Windows.Media.Color;
using MediaPoint = System.Windows.Point;

namespace TaskbarPulse.Views;

public partial class MonitorWidgetWindow : Window
{
    private readonly App _app;
    private TaskbarInfo? _taskbarInfo;
    private readonly DispatcherTimer _positionTimer;
    private readonly DispatcherTimer _toastTimer;
    private readonly ContextMenu _contextMenu;
    private readonly MenuItem _menuSwitchMode;
    private readonly MenuItem _menuLockPos;
    private readonly MenuItem _menuRestartAdmin;

    private IntPtr _hwnd;
    private bool _isDraggingTaskbarOffset;
    private bool _isDraggingFloating;
    private bool _isMenuOpen;
    private int _dragStartCursorX;
    private int _dragStartOffsetX;

    public MonitorWidgetWindow(App app, TaskbarInfo? taskbarInfo)
    {
        InitializeComponent();
        _app = app;
        _taskbarInfo = taskbarInfo;

        _contextMenu = (ContextMenu)Resources["WidgetMenu"];
        _menuSwitchMode = FindMenuItemByName(_contextMenu, "MenuSwitchMode");
        _menuLockPos = FindMenuItemByName(_contextMenu, "MenuLockPos");
        _menuRestartAdmin = FindMenuItemByName(_contextMenu, "MenuRestartAdmin");

        _positionTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        _positionTimer.Tick += (_, _) => MaintainPositionAndZOrder();

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
        _toastTimer.Tick += (_, _) =>
        {
            ToastBorder.Visibility = Visibility.Collapsed;
            _toastTimer.Stop();
        };

        Loaded += OnLoaded;
        SizeChanged += (_, _) =>
        {
            if (_app.SettingsService.Current.DisplayMode == DisplayMode.Taskbar)
                PositionOnTaskbar();
        };

        _app.SettingsService.SettingsChanged += ApplySettings;
        _app.ThemeService.ThemeChanged += OnThemeChanged;
        _app.MetricsUpdated += OnMetricsUpdated;
    }

    private static MenuItem FindMenuItemByName(ContextMenu menu, string name)
    {
        foreach (var item in menu.Items)
        {
            if (item is MenuItem mi && mi.Name == name)
                return mi;
        }
        return new MenuItem();
    }

    public void CleanupAndClose()
    {
        _positionTimer.Stop();
        _toastTimer.Stop();
        _app.SettingsService.SettingsChanged -= ApplySettings;
        _app.ThemeService.ThemeChanged -= OnThemeChanged;
        _app.MetricsUpdated -= OnMetricsUpdated;
        try { Close(); } catch { }
    }

    private void OnThemeChanged(bool _, bool __) => ApplyVisualStyle();

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        TaskbarHelper.ConfigureAsOverlayToolWindow(_hwnd);

        _menuRestartAdmin.Visibility = StartupService.IsAdministrator() ? Visibility.Collapsed : Visibility.Visible;

        if (_app.SettingsService.Current.DisplayMode == DisplayMode.Taskbar && _taskbarInfo != null)
        {
            // 设置任务栏为 Owner（非 WS_CHILD），既彻底零闪烁又保证位于任务栏之上
            TaskbarHelper.SetTaskbarAsOwner(_hwnd, _taskbarInfo.Hwnd);
        }

        ApplySettings(_app.SettingsService.Current);
        _positionTimer.Start();
    }

    public void ApplySettings(AppSettings s)
    {
        bool showNet = s.ShowNetwork;
        bool showCpuMem = s.ShowCpuUsage || s.ShowMemoryUsage;
        bool showTemp = s.ShowCpuTemp || s.ShowCpuFreq || s.ShowGpuTemp || s.ShowGpuUsage;
        bool showFps = s.ShowFps;

        PanelNetwork.Visibility = showNet ? Visibility.Visible : Visibility.Collapsed;
        RowCpuUsage.Visibility = s.ShowCpuUsage ? Visibility.Visible : Visibility.Collapsed;
        RowMemUsage.Visibility = s.ShowMemoryUsage ? Visibility.Visible : Visibility.Collapsed;
        PanelCpuMem.Visibility = showCpuMem ? Visibility.Visible : Visibility.Collapsed;

        RowCpuTemp.Visibility = (s.ShowCpuTemp || s.ShowCpuFreq) ? Visibility.Visible : Visibility.Collapsed;
        TxtCpuTemp.Visibility = s.ShowCpuTemp ? Visibility.Visible : Visibility.Collapsed;
        TxtCpuFreq.Visibility = s.ShowCpuFreq ? Visibility.Visible : Visibility.Collapsed;

        RowGpuTemp.Visibility = (s.ShowGpuTemp || s.ShowGpuUsage) ? Visibility.Visible : Visibility.Collapsed;
        TxtGpuTemp.Visibility = s.ShowGpuTemp ? Visibility.Visible : Visibility.Collapsed;
        TxtGpuUsage.Visibility = s.ShowGpuUsage ? Visibility.Visible : Visibility.Collapsed;

        PanelTemp.Visibility = showTemp ? Visibility.Visible : Visibility.Collapsed;
        PanelFps.Visibility = showFps ? Visibility.Visible : Visibility.Collapsed;

        bool isTaskbar = s.DisplayMode == DisplayMode.Taskbar;
        Div1.Visibility = (showNet && (showCpuMem || showTemp || showFps)) ? Visibility.Visible : Visibility.Collapsed;
        Div2.Visibility = (showCpuMem && (showTemp || showFps)) ? Visibility.Visible : Visibility.Collapsed;
        Div3.Visibility = (showTemp && showFps) ? Visibility.Visible : Visibility.Collapsed;

        _menuSwitchMode.Header = isTaskbar ? "切换到桌面悬浮窗" : "切换到任务栏模式";
        _menuLockPos.Visibility = isTaskbar ? Visibility.Collapsed : Visibility.Visible;
        _menuLockPos.IsChecked = s.LockFloatingPosition;

        ApplyVisualStyle();
        UpdateLayout();

        if (isTaskbar)
            PositionOnTaskbar();
        else
            RestoreFloatingPosition(s);
    }

    private void ApplyVisualStyle()
    {
        var s = _app.SettingsService.Current;
        if (s.DisplayMode == DisplayMode.Taskbar)
        {
            // 任务栏模式：完全无边框、无背景胶囊、纯净融合在任务栏上
            Opacity = 1.0;
            OuterGrid.Margin = new Thickness(0);
            RootBorder.CornerRadius = new CornerRadius(0);
            RootBorder.BorderThickness = new Thickness(0);
            RootBorder.BorderBrush = System.Windows.Media.Brushes.Transparent;
            RootBorder.Background = new SolidColorBrush(MediaColor.FromArgb(1, 0, 0, 0));
            GlassSheenLayer.Visibility = Visibility.Collapsed;
            GlassTopHighlight.Visibility = Visibility.Collapsed;
            ContentPanel.Margin = new Thickness(6, 2, 6, 2);

            PanelFps.Background = System.Windows.Media.Brushes.Transparent;
            PanelFps.BorderBrush = System.Windows.Media.Brushes.Transparent;
            PanelFps.BorderThickness = new Thickness(0);
            PanelFps.Padding = new Thickness(4, 0, 4, 0);

            Foreground = _app.ThemeService.IsTaskbarDark
                ? new SolidColorBrush(MediaColor.FromRgb(0xF5, 0xF5, 0xF7))
                : new SolidColorBrush(MediaColor.FromRgb(0x18, 0x18, 0x1B));
        }
        else
        {
            // 悬浮窗模式：Liquid Glass 液态玻璃胶囊风格
            Opacity = Math.Clamp(s.FloatingOpacity, 0.35, 1.0);
            OuterGrid.Margin = new Thickness(0);
            RootBorder.CornerRadius = new CornerRadius(18);
            RootBorder.BorderThickness = new Thickness(1.2);
            GlassSheenLayer.Visibility = Visibility.Visible;
            GlassTopHighlight.Visibility = Visibility.Visible;
            ContentPanel.Margin = new Thickness(14, 8, 14, 8);

            bool isDark = _app.ThemeService.IsDarkTheme;

            // 液态玻璃通透渐变底色
            var glassBg = new LinearGradientBrush
            {
                StartPoint = new MediaPoint(0, 0),
                EndPoint = new MediaPoint(1, 1)
            };
            if (isDark)
            {
                glassBg.GradientStops.Add(new GradientStop(MediaColor.FromArgb(0xB8, 0x24, 0x28, 0x34), 0.0));
                glassBg.GradientStops.Add(new GradientStop(MediaColor.FromArgb(0xC8, 0x15, 0x17, 0x1E), 0.55));
                glassBg.GradientStops.Add(new GradientStop(MediaColor.FromArgb(0xBC, 0x1D, 0x22, 0x2E), 1.0));
            }
            else
            {
                glassBg.GradientStops.Add(new GradientStop(MediaColor.FromArgb(0xCC, 0xFF, 0xFF, 0xFF), 0.0));
                glassBg.GradientStops.Add(new GradientStop(MediaColor.FromArgb(0xB8, 0xEC, 0xF2, 0xFA), 0.55));
                glassBg.GradientStops.Add(new GradientStop(MediaColor.FromArgb(0xC8, 0xF8, 0xFA, 0xFF), 1.0));
            }
            RootBorder.Background = glassBg;

            // 45° 液态玻璃折射高光边框（左上亮白折射 → 中间通透 → 右下柔和反光）
            var glassBorder = new LinearGradientBrush
            {
                StartPoint = new MediaPoint(0, 0),
                EndPoint = new MediaPoint(1, 1)
            };
            if (isDark)
            {
                glassBorder.GradientStops.Add(new GradientStop(MediaColor.FromArgb(0x78, 0xFF, 0xFF, 0xFF), 0.0));
                glassBorder.GradientStops.Add(new GradientStop(MediaColor.FromArgb(0x18, 0xFF, 0xFF, 0xFF), 0.45));
                glassBorder.GradientStops.Add(new GradientStop(MediaColor.FromArgb(0x42, 0x9E, 0xD8, 0xFF), 1.0));
            }
            else
            {
                glassBorder.GradientStops.Add(new GradientStop(MediaColor.FromArgb(0xDD, 0xFF, 0xFF, 0xFF), 0.0));
                glassBorder.GradientStops.Add(new GradientStop(MediaColor.FromArgb(0x30, 0x00, 0x00, 0x00), 0.5));
                glassBorder.GradientStops.Add(new GradientStop(MediaColor.FromArgb(0x88, 0xFF, 0xFF, 0xFF), 1.0));
            }
            RootBorder.BorderBrush = glassBorder;

            PanelFps.BorderThickness = new Thickness(1);
            PanelFps.Padding = new Thickness(10, 3, 10, 3);
            PanelFps.BorderBrush = new SolidColorBrush(isDark
                ? MediaColor.FromArgb(0x28, 0xFF, 0xFF, 0xFF)
                : MediaColor.FromArgb(0x20, 0x00, 0x00, 0x00));

            Foreground = (System.Windows.Media.Brush)FindResource("TextPrimaryBrush");
        }
    }

    private void OnMetricsUpdated(AppSettings s, SystemMetrics m)
    {
        if (_isDraggingFloating) return;

        // 1. 网速
        if (s.ShowNetwork)
        {
            var (upVal, upUnit) = SplitSpeed(m.UploadBytesPerSec);
            var (dlVal, dlUnit) = SplitSpeed(m.DownloadBytesPerSec);
            TxtUploadVal.Text = upVal;
            TxtUploadUnit.Text = upUnit;
            TxtDownloadVal.Text = dlVal;
            TxtDownloadUnit.Text = dlUnit;
        }

        // 2. CPU / 内存占用 + 微型进度条
        if (s.ShowCpuUsage)
        {
            TxtCpuUsage.Text = $"{m.CpuUsagePercent:0}%";
            TxtCpuUsage.Foreground = GetThresholdBrush(m.CpuUsagePercent, 75, 90, isBar: false);
            BarCpuUsage.Width = Math.Clamp(m.CpuUsagePercent / 100.0 * 66.0, 2, 66);
            BarCpuUsage.Background = GetThresholdBrush(m.CpuUsagePercent, 75, 90, isBar: true, defaultResource: "AccentBrush");
        }
        if (s.ShowMemoryUsage)
        {
            TxtMemUsage.Text = $"{m.MemoryUsagePercent:0}%";
            TxtMemUsage.Foreground = GetThresholdBrush(m.MemoryUsagePercent, 80, 92, isBar: false);
            BarMemUsage.Width = Math.Clamp(m.MemoryUsagePercent / 100.0 * 66.0, 2, 66);
            BarMemUsage.Background = GetThresholdBrush(m.MemoryUsagePercent, 80, 92, isBar: true, defaultResource: "UploadBrush");
        }

        // 3. 硬件温度 / CPU 主频 / GPU 使用率
        if (s.ShowCpuTemp)
        {
            TxtCpuTemp.Text = m.CpuTempCelsius.HasValue ? $"{m.CpuTempCelsius.Value:0}°" : "--°";
            TxtCpuTemp.Foreground = m.CpuTempCelsius.HasValue
                ? GetThresholdBrush(m.CpuTempCelsius.Value, 75, 88, isBar: false)
                : Foreground;
        }
        if (s.ShowCpuFreq)
        {
            TxtCpuFreq.Text = m.CpuFreqMhz.HasValue ? $"{m.CpuFreqMhz.Value / 1000.0:0.0}G" : "--G";
        }

        if (s.ShowGpuTemp)
        {
            TxtGpuTemp.Text = m.GpuTempCelsius.HasValue ? $"{m.GpuTempCelsius.Value:0}°" : "--°";
            TxtGpuTemp.Foreground = m.GpuTempCelsius.HasValue
                ? GetThresholdBrush(m.GpuTempCelsius.Value, 72, 85, isBar: false)
                : Foreground;
        }
        if (s.ShowGpuUsage)
        {
            TxtGpuUsage.Text = m.GpuUsagePercent.HasValue ? $"{m.GpuUsagePercent.Value:0}%" : "--%";
        }

        // 4. 游戏帧率（任务栏模式无底框，悬浮窗模式动态玻璃徽章）
        if (s.ShowFps)
        {
            bool isTaskbar = s.DisplayMode == DisplayMode.Taskbar;
            if (m.Fps.HasValue)
            {
                TxtFps.Text = $"{m.Fps.Value:0}";
                if (m.Fps.Value >= 60)
                {
                    TxtFps.Foreground = (System.Windows.Media.Brush)FindResource("UploadBrush");
                    PanelFps.Background = isTaskbar ? System.Windows.Media.Brushes.Transparent : (System.Windows.Media.Brush)FindResource("FpsGoodBgBrush");
                }
                else if (m.Fps.Value >= 30)
                {
                    TxtFps.Foreground = (System.Windows.Media.Brush)FindResource("WarnBrush");
                    PanelFps.Background = isTaskbar ? System.Windows.Media.Brushes.Transparent : (System.Windows.Media.Brush)FindResource("FpsWarnBgBrush");
                }
                else
                {
                    TxtFps.Foreground = (System.Windows.Media.Brush)FindResource("DangerBrush");
                    PanelFps.Background = isTaskbar ? System.Windows.Media.Brushes.Transparent : (System.Windows.Media.Brush)FindResource("FpsBadBgBrush");
                }
            }
            else
            {
                TxtFps.Text = "--";
                TxtFps.Foreground = Foreground;
                PanelFps.Background = isTaskbar ? System.Windows.Media.Brushes.Transparent : (System.Windows.Media.Brush)FindResource("FpsIdleBgBrush");
            }
        }

        // 详细悬停提示
        var today = _app.TrafficHistoryService.GetTodayRecord();
        var memUsedGb = m.MemoryUsedBytes / (1024.0 * 1024 * 1024);
        var memTotalGb = m.MemoryTotalBytes / (1024.0 * 1024 * 1024);
        var tipLines = new List<string>
        {
            $"今日流量：▲ {HardwareMonitorService.FormatBytes(today.UploadBytes)}   ▼ {HardwareMonitorService.FormatBytes(today.DownloadBytes)}",
            $"内存使用：{memUsedGb:0.1} / {memTotalGb:0.1} GB ({m.MemoryUsagePercent:0.0}%)"
        };
        if (!string.IsNullOrWhiteSpace(m.CpuName))
            tipLines.Add($"CPU：{m.CpuName}" + (m.CpuFreqMhz.HasValue ? $" ({m.CpuFreqMhz.Value / 1000.0:0.00} GHz)" : ""));
        if (!string.IsNullOrWhiteSpace(m.GpuName))
            tipLines.Add($"GPU：{m.GpuName}" + (m.GpuUsagePercent.HasValue ? $" ({m.GpuUsagePercent.Value:0}%)" : ""));
        if (s.ShowFps)
        {
            var fpsInfo = m.Fps.HasValue ? $"{m.Fps.Value:0} FPS（{m.FpsSource}）" : $"待机（{m.FpsSource}）";
            tipLines.Add($"帧率：{fpsInfo}" + (string.IsNullOrWhiteSpace(m.ForegroundAppName) ? "" : $" [{m.ForegroundAppName}]"));
        }
        tipLines.Add(s.DisplayMode == DisplayMode.Taskbar
            ? "按住 Alt 拖动可微调任务栏位置 · 右键打开菜单"
            : "左键拖动 · 双击执行快捷动作 · 右键打开菜单");

        RootBorder.ToolTip = string.Join("\n", tipLines);
    }

    private static (string Value, string Unit) SplitSpeed(double bytesPerSec)
    {
        if (bytesPerSec < 1024) return ($"{bytesPerSec:0}", "B/s");
        if (bytesPerSec < 1024 * 1024) return ($"{bytesPerSec / 1024.0:0.0}", "KB/s");
        if (bytesPerSec < 1024.0 * 1024 * 1024) return ($"{bytesPerSec / (1024.0 * 1024.0):0.00}", "MB/s");
        return ($"{bytesPerSec / (1024.0 * 1024.0 * 1024.0):0.00}", "GB/s");
    }

    private System.Windows.Media.Brush GetThresholdBrush(double value, double warn, double danger, bool isBar, string defaultResource = "")
    {
        if (value >= danger) return (System.Windows.Media.Brush)FindResource("DangerBrush");
        if (value >= warn) return (System.Windows.Media.Brush)FindResource("WarnBrush");
        return isBar && !string.IsNullOrEmpty(defaultResource)
            ? (System.Windows.Media.Brush)FindResource(defaultResource)
            : Foreground;
    }

    private void MaintainPositionAndZOrder()
    {
        if (_hwnd == IntPtr.Zero || _isDraggingFloating || _isMenuOpen) return;
        var s = _app.SettingsService.Current;

        if (s.DisplayMode == DisplayMode.Taskbar)
        {
            if (_taskbarInfo != null)
            {
                var refreshed = TaskbarHelper.RefreshTaskbarInfo(_taskbarInfo.Hwnd, _taskbarInfo.IsPrimary);
                if (refreshed != null) _taskbarInfo = refreshed;
            }

            bool fullscreen = s.HideOnFullscreen && _taskbarInfo != null &&
                              TaskbarHelper.IsMonitorFullscreen(_hwnd, _taskbarInfo.MonitorRect);
            if (fullscreen)
            {
                if (Visibility == Visibility.Visible) Visibility = Visibility.Hidden;
                return;
            }
            if (Visibility != Visibility.Visible) Visibility = Visibility.Visible;

            if (!_isDraggingTaskbarOffset)
                PositionOnTaskbar();
            TaskbarHelper.KeepTopMostNoActivate(_hwnd);
        }
        else
        {
            if (Visibility != Visibility.Visible) Visibility = Visibility.Visible;
            TaskbarHelper.KeepTopMostNoActivate(_hwnd);
        }
    }

    private void PositionOnTaskbar()
    {
        var tb = _taskbarInfo;
        if (tb == null)
        {
            tb = TaskbarHelper.GetAllTaskbars().FirstOrDefault();
            if (tb == null) return;
            _taskbarInfo = tb;
        }

        double offsetX = tb.IsPrimary
            ? _app.SettingsService.Current.TaskbarOffsetX
            : _app.SettingsService.Current.SecondaryTaskbarOffsetX;

        var dpi = VisualTreeHelper.GetDpi(this);
        double scaleX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : tb.DpiScaleX;
        double scaleY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : tb.DpiScaleY;

        double taskbarTopDip = tb.TaskbarRect.Top / scaleY;
        double taskbarHeightDip = tb.TaskbarRect.Height / scaleY;
        double anchorRightDip = tb.AnchorRightX / scaleX;

        double w = ActualWidth > 0 ? ActualWidth : 280;
        double h = ActualHeight > 0 ? ActualHeight : 36;

        double left = anchorRightDip - w - offsetX;
        double top = taskbarTopDip + (taskbarHeightDip - h) / 2.0;

        if (Math.Abs(Left - left) > 0.5) Left = left;
        if (Math.Abs(Top - top) > 0.5) Top = top;
    }

    private void RestoreFloatingPosition(AppSettings s)
    {
        var workArea = SystemParameters.WorkArea;
        if (s.FloatingLeft >= 0 && s.FloatingTop >= 0 &&
            s.FloatingLeft < workArea.Right - 40 && s.FloatingTop < workArea.Bottom - 20)
        {
            Left = s.FloatingLeft;
            Top = s.FloatingTop;
        }
        else
        {
            Left = workArea.Right - (ActualWidth > 0 ? ActualWidth : 340) - 20;
            Top = workArea.Top + 18;
        }
    }

    /// <summary>
    /// 手动激活窗口并弹出右键菜单：
    /// 1. 暂停 TopMost 刷新避免窗口压住菜单导致重叠
    /// 2. 调用 SetForegroundWindow 确保点击电脑任意位置立即关闭菜单
    /// </summary>
    private void OnMouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        _isMenuOpen = true;
        TaskbarHelper.ActivateForContextMenu(_hwnd);
        _contextMenu.PlacementTarget = this;
        _contextMenu.IsOpen = true;
    }

    private void OnContextMenuOpened(object sender, RoutedEventArgs e) => _isMenuOpen = true;
    private void OnContextMenuClosed(object sender, RoutedEventArgs e) => _isMenuOpen = false;

    private void OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount >= 2) return;

        var s = _app.SettingsService.Current;
        if (s.DisplayMode == DisplayMode.Floating)
        {
            if (s.LockFloatingPosition) return;

            _isDraggingFloating = true;
            try
            {
                DragMove();
            }
            finally
            {
                _isDraggingFloating = false;
            }

            // 边缘自动吸附（16px 阈值）
            var wa = SystemParameters.WorkArea;
            if (Math.Abs(Left - wa.Left) < 16) Left = wa.Left + 4;
            else if (Math.Abs((Left + ActualWidth) - wa.Right) < 16) Left = wa.Right - ActualWidth - 4;
            if (Math.Abs(Top - wa.Top) < 16) Top = wa.Top + 4;
            else if (Math.Abs((Top + ActualHeight) - wa.Bottom) < 16) Top = wa.Bottom - ActualHeight - 4;

            s.FloatingLeft = Left;
            s.FloatingTop = Top;
            _app.SettingsService.Save(s);
        }
        else if ((Keyboard.Modifiers & ModifierKeys.Alt) == ModifierKeys.Alt)
        {
            _isDraggingTaskbarOffset = true;
            _dragStartCursorX = TaskbarHelper.GetCursorScreenX();
            _dragStartOffsetX = (_taskbarInfo?.IsPrimary ?? true)
                ? s.TaskbarOffsetX
                : s.SecondaryTaskbarOffsetX;
            CaptureMouse();
            MouseMove += OnTaskbarDragMove;
            MouseLeftButtonUp += OnTaskbarDragUp;
        }
    }

    private void OnTaskbarDragMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_isDraggingTaskbarOffset) return;
        int currentX = TaskbarHelper.GetCursorScreenX();
        double scaleX = _taskbarInfo?.DpiScaleX ?? 1.0;
        if (scaleX <= 0) scaleX = 1.0;
        double dxDip = (currentX - _dragStartCursorX) / scaleX;

        var s = _app.SettingsService.Current;
        int newOffset = Math.Clamp(_dragStartOffsetX - (int)Math.Round(dxDip), -200, 2000);
        if (_taskbarInfo?.IsPrimary ?? true)
            s.TaskbarOffsetX = newOffset;
        else
            s.SecondaryTaskbarOffsetX = newOffset;
        PositionOnTaskbar();
    }

    private void OnTaskbarDragUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDraggingTaskbarOffset) return;
        _isDraggingTaskbarOffset = false;
        ReleaseMouseCapture();
        MouseMove -= OnTaskbarDragMove;
        MouseLeftButtonUp -= OnTaskbarDragUp;
        _app.SettingsService.Save(_app.SettingsService.Current);
    }

    private void OnMouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;

        var s = _app.SettingsService.Current;
        switch (s.DoubleClickAction)
        {
            case DoubleClickAction.CleanMemory:
                _app.TriggerCleanMemory();
                break;
            case DoubleClickAction.OpenTaskManager:
                OpenTaskManager();
                break;
            case DoubleClickAction.OpenCustomApp:
                if (!string.IsNullOrWhiteSpace(s.CustomAppPath) && File.Exists(s.CustomAppPath))
                {
                    try { Process.Start(new ProcessStartInfo(s.CustomAppPath) { UseShellExecute = true }); }
                    catch { }
                }
                else
                {
                    ShowToast("请先在设置中指定自定义程序路径");
                }
                break;
        }
    }

    public void ShowToast(string message)
    {
        TxtToast.Text = message;
        ToastBorder.Visibility = Visibility.Visible;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    private static void OpenTaskManager()
    {
        try { Process.Start(new ProcessStartInfo("taskmgr.exe") { UseShellExecute = true }); }
        catch { }
    }

    private void OnSwitchModeClick(object sender, RoutedEventArgs e) => _app.ToggleDisplayMode();

    private void OnLockPositionClick(object sender, RoutedEventArgs e)
    {
        var s = _app.SettingsService.Current;
        s.LockFloatingPosition = _menuLockPos.IsChecked;
        _app.SettingsService.Save(s);
    }

    private void OnCleanMemoryClick(object sender, RoutedEventArgs e) => _app.TriggerCleanMemory();
    private void OnOpenHistoryClick(object sender, RoutedEventArgs e) => _app.ShowTrafficHistory();
    private void OnOpenTaskManagerClick(object sender, RoutedEventArgs e) => OpenTaskManager();
    private void OnOpenSettingsClick(object sender, RoutedEventArgs e) => _app.ShowSettings();
    private void OnRestartAdminClick(object sender, RoutedEventArgs e) => StartupService.RestartAsAdministrator();
    private void OnExitClick(object sender, RoutedEventArgs e) => _app.ExitApplication();
}
