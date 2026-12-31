using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using TaskbarPulse.Models;
using TaskbarPulse.Services;
using MediaColor = System.Windows.Media.Color;

namespace TaskbarPulse.Views;

public partial class MonitorWidgetWindow : Window
{
    private readonly App _app;
    private readonly DispatcherTimer _sampleTimer;
    private readonly DispatcherTimer _positionTimer;
    private readonly DispatcherTimer _toastTimer;
    private IntPtr _hwnd;
    private bool _isDraggingTaskbarOffset;
    private double _dragStartScreenX;
    private int _dragStartOffsetX;

    public MonitorWidgetWindow(App app)
    {
        InitializeComponent();
        _app = app;

        _sampleTimer = new DispatcherTimer();
        _sampleTimer.Tick += (_, _) => OnSampleTick();

        _positionTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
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
        _app.ThemeService.ThemeChanged += (_, _) => ApplyVisualStyle();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        TaskbarHelper.ConfigureAsOverlayToolWindow(_hwnd);

        MenuRestartAdmin.Visibility = StartupService.IsAdministrator() ? Visibility.Collapsed : Visibility.Visible;

        ApplySettings(_app.SettingsService.Current);
        OnSampleTick();

        _sampleTimer.Start();
        _positionTimer.Start();
    }

    public void ApplySettings(AppSettings s)
    {
        _sampleTimer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(s.RefreshIntervalMs, 500, 10000));

        // 显隐控制
        PanelNetwork.Visibility = s.ShowNetwork ? Visibility.Visible : Visibility.Collapsed;
        RowCpuUsage.Visibility = s.ShowCpuUsage ? Visibility.Visible : Visibility.Collapsed;
        RowMemUsage.Visibility = s.ShowMemoryUsage ? Visibility.Visible : Visibility.Collapsed;
        PanelCpuMem.Visibility = (s.ShowCpuUsage || s.ShowMemoryUsage) ? Visibility.Visible : Visibility.Collapsed;

        RowCpuTemp.Visibility = (s.ShowCpuTemp || s.ShowCpuFreq) ? Visibility.Visible : Visibility.Collapsed;
        TxtCpuTemp.Visibility = s.ShowCpuTemp ? Visibility.Visible : Visibility.Collapsed;
        TxtCpuFreq.Visibility = s.ShowCpuFreq ? Visibility.Visible : Visibility.Collapsed;

        RowGpuTemp.Visibility = (s.ShowGpuTemp || s.ShowGpuUsage) ? Visibility.Visible : Visibility.Collapsed;
        TxtGpuTemp.Visibility = s.ShowGpuTemp ? Visibility.Visible : Visibility.Collapsed;
        TxtGpuUsage.Visibility = s.ShowGpuUsage ? Visibility.Visible : Visibility.Collapsed;

        PanelTemp.Visibility = (RowCpuTemp.Visibility == Visibility.Visible || RowGpuTemp.Visibility == Visibility.Visible)
            ? Visibility.Visible : Visibility.Collapsed;

        PanelFps.Visibility = s.ShowFps ? Visibility.Visible : Visibility.Collapsed;

        // 菜单同步
        MenuSwitchMode.Header = s.DisplayMode == DisplayMode.Taskbar ? "切换到桌面悬浮窗" : "切换到任务栏模式";
        MenuLockPos.Visibility = s.DisplayMode == DisplayMode.Floating ? Visibility.Visible : Visibility.Collapsed;
        MenuLockPos.IsChecked = s.LockFloatingPosition;

        ApplyVisualStyle();
        UpdateLayout();

        if (s.DisplayMode == DisplayMode.Taskbar)
        {
            PositionOnTaskbar();
        }
        else
        {
            RestoreFloatingPosition(s);
        }
    }

    private void ApplyVisualStyle()
    {
        var s = _app.SettingsService.Current;
        if (s.DisplayMode == DisplayMode.Taskbar)
        {
            Opacity = 1.0;
            RootBorder.Background = new SolidColorBrush(MediaColor.FromArgb(1, 0, 0, 0)); // 保持鼠标命中测试
            RootBorder.BorderBrush = System.Windows.Media.Brushes.Transparent;
            RootBorder.CornerRadius = new CornerRadius(4);
            RootBorder.Padding = new Thickness(6, 2, 6, 2);

            var fg = _app.ThemeService.IsTaskbarDark
                ? new SolidColorBrush(MediaColor.FromRgb(0xF5, 0xF5, 0xF5))
                : new SolidColorBrush(MediaColor.FromRgb(0x16, 0x16, 0x16));
            Foreground = fg;
        }
        else
        {
            Opacity = Math.Clamp(s.FloatingOpacity, 0.35, 1.0);
            RootBorder.Background = (System.Windows.Media.Brush)FindResource("FloatingBgBrush");
            RootBorder.BorderBrush = (System.Windows.Media.Brush)FindResource("BorderSubtleBrush");
            RootBorder.CornerRadius = new CornerRadius(10);
            RootBorder.Padding = new Thickness(12, 6, 12, 6);
            Foreground = (System.Windows.Media.Brush)FindResource("TextPrimaryBrush");
        }
    }

    private void OnSampleTick()
    {
        var s = _app.SettingsService.Current;
        var m = _app.HardwareService.Sample(s);

        // 累计历史流量
        _app.TrafficHistoryService.AddTraffic(m.DeltaUploadBytes, m.DeltaDownloadBytes);

        // 更新网速
        if (s.ShowNetwork)
        {
            TxtUpload.Text = HardwareMonitorService.FormatSpeed(m.UploadBytesPerSec);
            TxtDownload.Text = HardwareMonitorService.FormatSpeed(m.DownloadBytesPerSec);
        }

        // 更新 CPU / 内存
        if (s.ShowCpuUsage)
        {
            TxtCpuUsage.Text = $"{m.CpuUsagePercent:0}%";
            TxtCpuUsage.Foreground = GetThresholdBrush(m.CpuUsagePercent, 75, 90);
        }
        if (s.ShowMemoryUsage)
        {
            TxtMemUsage.Text = $"{m.MemoryUsagePercent:0}%";
            TxtMemUsage.Foreground = GetThresholdBrush(m.MemoryUsagePercent, 80, 92);
        }

        // 更新 CPU 温度与频率
        if (s.ShowCpuTemp)
        {
            TxtCpuTemp.Text = m.CpuTempCelsius.HasValue ? $"{m.CpuTempCelsius.Value:0}°C" : "--°C";
            TxtCpuTemp.Foreground = m.CpuTempCelsius.HasValue
                ? GetThresholdBrush(m.CpuTempCelsius.Value, 75, 88)
                : Foreground;
        }
        if (s.ShowCpuFreq)
        {
            TxtCpuFreq.Text = m.CpuFreqMhz.HasValue ? $"{m.CpuFreqMhz.Value / 1000.0:0.00}G" : "";
        }

        // 更新 GPU 温度与占用
        if (s.ShowGpuTemp)
        {
            TxtGpuTemp.Text = m.GpuTempCelsius.HasValue ? $"{m.GpuTempCelsius.Value:0}°C" : "--°C";
            TxtGpuTemp.Foreground = m.GpuTempCelsius.HasValue
                ? GetThresholdBrush(m.GpuTempCelsius.Value, 72, 85)
                : Foreground;
        }
        if (s.ShowGpuUsage)
        {
            TxtGpuUsage.Text = m.GpuUsagePercent.HasValue ? $"{m.GpuUsagePercent.Value:0}%" : "";
        }

        // 更新游戏帧率 (FPS)
        if (s.ShowFps)
        {
            if (m.Fps.HasValue)
            {
                TxtFps.Text = $"{m.Fps.Value:0}";
                if (m.Fps.Value >= 60)
                    TxtFps.Foreground = (System.Windows.Media.Brush)FindResource("UploadBrush");
                else if (m.Fps.Value >= 30)
                    TxtFps.Foreground = (System.Windows.Media.Brush)FindResource("WarnBrush");
                else
                    TxtFps.Foreground = (System.Windows.Media.Brush)FindResource("DangerBrush");
            }
            else
            {
                TxtFps.Text = "--";
                TxtFps.Foreground = Foreground;
            }
        }

        // 详细悬停提示
        var today = _app.TrafficHistoryService.GetTodayRecord();
        var memUsedGb = m.MemoryUsedBytes / (1024.0 * 1024 * 1024);
        var memTotalGb = m.MemoryTotalBytes / (1024.0 * 1024 * 1024);
        var tipLines = new List<string>
        {
            $"今日流量：↑ {HardwareMonitorService.FormatBytes(today.UploadBytes)}   ↓ {HardwareMonitorService.FormatBytes(today.DownloadBytes)}",
            $"内存使用：{memUsedGb:0.1} / {memTotalGb:0.1} GB ({m.MemoryUsagePercent:0.0}%)"
        };
        if (!string.IsNullOrWhiteSpace(m.CpuName))
            tipLines.Add($"CPU：{m.CpuName}");
        if (!string.IsNullOrWhiteSpace(m.GpuName))
            tipLines.Add($"GPU：{m.GpuName}");
        if (s.ShowFps)
        {
            var fpsInfo = m.Fps.HasValue ? $"{m.Fps.Value:0} FPS（{m.FpsSource}）" : $"无活动帧（{m.FpsSource}）";
            tipLines.Add($"帧率：{fpsInfo}" + (string.IsNullOrWhiteSpace(m.ForegroundAppName) ? "" : $" [{m.ForegroundAppName}]"));
        }
        tipLines.Add(s.DisplayMode == DisplayMode.Taskbar
            ? "提示：按住 Alt 拖动可微调任务栏水平位置，右键打开菜单"
            : "提示：左键拖动位置，双击执行快捷动作，右键打开菜单");

        RootBorder.ToolTip = string.Join("\n", tipLines);
    }

    private System.Windows.Media.Brush GetThresholdBrush(double value, double warn, double danger)
    {
        if (value >= danger) return (System.Windows.Media.Brush)FindResource("DangerBrush");
        if (value >= warn) return (System.Windows.Media.Brush)FindResource("WarnBrush");
        return Foreground;
    }

    private void MaintainPositionAndZOrder()
    {
        if (_hwnd == IntPtr.Zero) return;
        var s = _app.SettingsService.Current;

        if (s.DisplayMode == DisplayMode.Taskbar)
        {
            bool fullscreen = s.HideOnFullscreen && TaskbarHelper.IsForegroundFullscreen(_hwnd);
            if (fullscreen)
            {
                if (Visibility == Visibility.Visible) Visibility = Visibility.Hidden;
                return;
            }
            if (Visibility != Visibility.Visible) Visibility = Visibility.Visible;

            if (!_isDraggingTaskbarOffset)
            {
                PositionOnTaskbar();
            }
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
        if (!TaskbarHelper.TryGetTaskbarBounds(out var taskbarRect, out var trayRect))
            return;

        var dpi = VisualTreeHelper.GetDpi(this);
        double scaleX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
        double scaleY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;

        double taskbarTopDip = taskbarRect.Top / scaleY;
        double taskbarHeightDip = taskbarRect.Height / scaleY;
        double trayLeftDip = trayRect.Left / scaleX;

        double w = ActualWidth > 0 ? ActualWidth : 240;
        double h = ActualHeight > 0 ? ActualHeight : 36;

        double left = trayLeftDip - w - _app.SettingsService.Current.TaskbarOffsetX;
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
            Left = workArea.Right - (ActualWidth > 0 ? ActualWidth : 280) - 24;
            Top = workArea.Bottom - (ActualHeight > 0 ? ActualHeight : 48) - 24;
        }
    }

    private void OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount >= 2) return;

        var s = _app.SettingsService.Current;
        if (s.DisplayMode == DisplayMode.Floating)
        {
            if (s.LockFloatingPosition) return;

            DragMove();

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
            // 任务栏模式下按住 Alt 拖动可微调水平偏移量
            _isDraggingTaskbarOffset = true;
            _dragStartScreenX = PointToScreen(e.GetPosition(this)).X;
            _dragStartOffsetX = s.TaskbarOffsetX;
            CaptureMouse();
            MouseMove += OnTaskbarDragMove;
            MouseLeftButtonUp += OnTaskbarDragUp;
        }
    }

    private void OnTaskbarDragMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_isDraggingTaskbarOffset) return;
        double currentX = PointToScreen(e.GetPosition(this)).X;
        var dpi = VisualTreeHelper.GetDpi(this);
        double dxDip = (currentX - _dragStartScreenX) / (dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0);

        var s = _app.SettingsService.Current;
        s.TaskbarOffsetX = Math.Clamp(_dragStartOffsetX - (int)Math.Round(dxDip), -200, 800);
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
        s.LockFloatingPosition = MenuLockPos.IsChecked;
        _app.SettingsService.Save(s);
    }

    private void OnCleanMemoryClick(object sender, RoutedEventArgs e) => _app.TriggerCleanMemory();
    private void OnOpenHistoryClick(object sender, RoutedEventArgs e) => _app.ShowTrafficHistory();
    private void OnOpenTaskManagerClick(object sender, RoutedEventArgs e) => OpenTaskManager();
    private void OnOpenSettingsClick(object sender, RoutedEventArgs e) => _app.ShowSettings();
    private void OnRestartAdminClick(object sender, RoutedEventArgs e) => StartupService.RestartAsAdministrator();
    private void OnExitClick(object sender, RoutedEventArgs e) => _app.ExitApplication();
}
