using System.Drawing;
using System.Threading;
using System.Windows;
using TaskbarPulse.Models;
using TaskbarPulse.Services;
using TaskbarPulse.Views;
using Forms = System.Windows.Forms;

namespace TaskbarPulse;

public partial class App : System.Windows.Application
{
    private Mutex? _singleInstanceMutex;
    private Forms.NotifyIcon? _trayIcon;

    public SettingsService SettingsService { get; private set; } = null!;
    public ThemeService ThemeService { get; private set; } = null!;
    public HardwareMonitorService HardwareService { get; private set; } = null!;
    public TrafficHistoryService TrafficHistoryService { get; private set; } = null!;

    private MonitorWidgetWindow? _monitorWindow;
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
        SettingsService.SettingsChanged += s => ThemeService.ApplyPreference(s.Theme);

        InitTrayIcon();

        _monitorWindow = new MonitorWidgetWindow(this);
        _monitorWindow.Show();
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
                _monitorWindow?.ShowToast(msg);
                _trayIcon?.ShowBalloonTip(2000, "内存清理完成", msg, Forms.ToolTipIcon.Info);
            });
        });
    }

    public void ExitApplication()
    {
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
