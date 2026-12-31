using System.Drawing;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using TaskbarPulse.Models;
using TaskbarPulse.Services;
using TaskbarPulse.Views;
using Forms = System.Windows.Forms;

namespace TaskbarPulse;

public partial class App : System.Windows.Application
{
    private Mutex? _singleInstanceMutex;
    private Forms.NotifyIcon? _trayIcon;
    private DispatcherTimer? _centralSampleTimer;
    private int _isSampling;

    public SettingsService SettingsService { get; private set; } = null!;
    public ThemeService ThemeService { get; private set; } = null!;
    public HardwareMonitorService HardwareService { get; private set; } = null!;
    public TrafficHistoryService TrafficHistoryService { get; private set; } = null!;

    public event Action<AppSettings, SystemMetrics>? MetricsUpdated;

    private readonly List<MonitorWidgetWindow> _widgetWindows = new();
    private DisplayMode? _activeWindowMode;
    private SettingsWindow? _settingsWindow;
    private TrafficHistoryWindow? _historyWindow;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstanceMutex = new Mutex(true, "TaskbarPulse_SingleInstance_Mutex_v1", out bool createdNew);
        if (!createdNew)
        {
            System.Windows.MessageBox.Show(
                "TaskbarPulse 已在运行中，请在任务栏或系统托盘查看。",
                "TaskbarPulse",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            Shutdown();
            return;
        }

        SettingsService = new SettingsService();
        ThemeService = new ThemeService();
        TrafficHistoryService = new TrafficHistoryService(SettingsService.DataDirectory);
        HardwareService = new HardwareMonitorService();

        ThemeService.ApplyPreference(SettingsService.Current.Theme);
        SettingsService.SettingsChanged += OnSettingsChanged;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;

        InitTrayIcon();
        RebuildMonitorWindows(SettingsService.Current.DisplayMode);
        StartCentralSampler();
    }

    private void StartCentralSampler()
    {
        _centralSampleTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(Math.Clamp(SettingsService.Current.RefreshIntervalMs, 500, 10000))
        };
        _centralSampleTimer.Tick += (_, _) => TriggerSampleOnce();
        _centralSampleTimer.Start();
        TriggerSampleOnce();
    }

    private void TriggerSampleOnce()
    {
        if (Interlocked.CompareExchange(ref _isSampling, 1, 0) != 0) return;

        var settings = SettingsService.Current;
        Task.Run(() =>
        {
            try
            {
                var metrics = HardwareService.Sample(settings);
                TrafficHistoryService.AddTraffic(metrics.DeltaUploadBytes, metrics.DeltaDownloadBytes);
                Dispatcher.BeginInvoke(() => MetricsUpdated?.Invoke(settings, metrics), DispatcherPriority.Background);
            }
            catch { }
            finally
            {
                Interlocked.Exchange(ref _isSampling, 0);
            }
        });
    }

    private void OnSettingsChanged(AppSettings s)
    {
        ThemeService.ApplyPreference(s.Theme);
        if (_centralSampleTimer != null)
        {
            _centralSampleTimer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(s.RefreshIntervalMs, 500, 10000));
        }

        if (_activeWindowMode != s.DisplayMode)
        {
            RebuildMonitorWindows(s.DisplayMode);
        }
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (SettingsService.Current.DisplayMode == DisplayMode.Taskbar)
            {
                RebuildMonitorWindows(DisplayMode.Taskbar);
            }
        });
    }

    /// <summary>
    /// 按当前模式重建监控窗口：
    /// - 任务栏模式：为每个显示器的任务栏各创建一个无框窗口（双屏/多屏同时显示）
    /// - 悬浮窗模式：仅显示 1 个液态玻璃悬浮窗
    /// </summary>
    private void RebuildMonitorWindows(DisplayMode mode)
    {
        foreach (var w in _widgetWindows)
        {
            w.CleanupAndClose();
        }
        _widgetWindows.Clear();
        _activeWindowMode = mode;

        if (mode == DisplayMode.Taskbar)
        {
            var taskbars = TaskbarHelper.GetAllTaskbars();
            if (taskbars.Count == 0)
            {
                var fallback = new MonitorWidgetWindow(this, null);
                _widgetWindows.Add(fallback);
                fallback.Show();
            }
            else
            {
                foreach (var tb in taskbars)
                {
                    var win = new MonitorWidgetWindow(this, tb);
                    _widgetWindows.Add(win);
                    win.Show();
                }
            }
        }
        else
        {
            var floating = new MonitorWidgetWindow(this, null);
            _widgetWindows.Add(floating);
            floating.Show();
        }

        TriggerSampleOnce();
    }

    private void InitTrayIcon()
    {
        _trayIcon = new Forms.NotifyIcon
        {
            Icon = CreateAppIcon(),
            Text = "TaskbarPulse — 系统与帧率监视器",
            Visible = true
        };

        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("切换 任务栏 / 悬浮窗模式", null, (_, _) => ToggleDisplayMode());
        menu.Items.Add("历史流量统计", null, (_, _) => ShowTrafficHistory());
        menu.Items.Add("立即清理内存", null, (_, _) => TriggerCleanMemory());
        menu.Items.Add("设置", null, (_, _) => ShowSettings());
        menu.Items.Add(new Forms.ToolStripSeparator());
        if (!StartupService.IsAdministrator())
        {
            menu.Items.Add("以管理员身份重启（解锁完整测温与 FPS）", null, (_, _) => StartupService.RestartAsAdministrator());
            menu.Items.Add(new Forms.ToolStripSeparator());
        }
        menu.Items.Add("退出 TaskbarPulse", null, (_, _) => ExitApplication());

        _trayIcon.ContextMenuStrip = menu;
        _trayIcon.DoubleClick += (_, _) => ShowSettings();
    }

    private static Icon CreateAppIcon()
    {
        using var bmp = new Bitmap(32, 32);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);

        using var bgBrush = new SolidBrush(Color.FromArgb(255, 0, 120, 212));
        g.FillEllipse(bgBrush, 2, 2, 28, 28);

        using var pen = new Pen(Color.White, 2.6f)
        {
            StartCap = System.Drawing.Drawing2D.LineCap.Round,
            EndCap = System.Drawing.Drawing2D.LineCap.Round,
            LineJoin = System.Drawing.Drawing2D.LineJoin.Round
        };
        g.DrawLines(pen, [
            new PointF(6, 17),
            new PointF(11, 17),
            new PointF(14, 9),
            new PointF(18, 23),
            new PointF(21, 15),
            new PointF(26, 15)
        ]);

        var hIcon = bmp.GetHicon();
        return Icon.FromHandle(hIcon);
    }

    public void ToggleDisplayMode()
    {
        var s = SettingsService.Current;
        s.DisplayMode = s.DisplayMode == DisplayMode.Taskbar ? DisplayMode.Floating : DisplayMode.Taskbar;
        SettingsService.Save(s);
    }

    public void ShowSettings()
    {
        if (_settingsWindow == null || !_settingsWindow.IsLoaded)
        {
            _settingsWindow = new SettingsWindow(this);
            _settingsWindow.Closed += (_, _) => _settingsWindow = null;
            _settingsWindow.Show();
        }
        else
        {
            if (_settingsWindow.WindowState == WindowState.Minimized)
                _settingsWindow.WindowState = WindowState.Normal;
            _settingsWindow.Activate();
        }
    }

    public void ShowTrafficHistory()
    {
        if (_historyWindow == null || !_historyWindow.IsLoaded)
        {
            _historyWindow = new TrafficHistoryWindow(this);
            _historyWindow.Closed += (_, _) => _historyWindow = null;
            _historyWindow.Show();
        }
        else
        {
            if (_historyWindow.WindowState == WindowState.Minimized)
                _historyWindow.WindowState = WindowState.Normal;
            _historyWindow.Activate();
        }
    }

    public void TriggerCleanMemory()
    {
        Task.Run(() =>
        {
            var result = MemoryCleanerService.CleanMemory();
            Dispatcher.BeginInvoke(() =>
            {
                var releasedText = HardwareMonitorService.FormatBytes(result.ReleasedBytes);
                var msg = $"已释放 {releasedText}（内存 {result.BeforePercent:0}% → {result.AfterPercent:0}%）";
                foreach (var w in _widgetWindows) w.ShowToast(msg);
                _trayIcon?.ShowBalloonTip(2000, "内存清理完成", msg, Forms.ToolTipIcon.Info);
            });
        });
    }

    public void ExitApplication()
    {
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        _centralSampleTimer?.Stop();

        foreach (var w in _widgetWindows) w.CleanupAndClose();
        _widgetWindows.Clear();

        TrafficHistoryService.Flush();
        HardwareService.Dispose();
        ThemeService.Dispose();

        if (_trayIcon != null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _trayIcon = null;
        }

        _singleInstanceMutex?.ReleaseMutex();
        _singleInstanceMutex?.Dispose();
        Shutdown();
    }
}
