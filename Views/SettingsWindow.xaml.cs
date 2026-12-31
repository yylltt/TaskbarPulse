using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using TaskbarPulse.Models;
using TaskbarPulse.Services;

namespace TaskbarPulse.Views;

public partial class SettingsWindow : Window
{
    private readonly App _app;
    private bool _initializing = true;

    public SettingsWindow(App app)
    {
        InitializeComponent();
        _app = app;

        Loaded += (_, _) =>
        {
            ThemeService.ApplyWindowChrome(this, _app.ThemeService.IsDarkTheme);
            LoadSettingsToUi();
        };
    }

    private void LoadSettingsToUi()
    {
        _initializing = true;

        var s = _app.SettingsService.Current;
        bool isAdmin = StartupService.IsAdministrator();

        TxtAdminStatus.Text = isAdmin
            ? "当前以管理员身份运行：已解锁完整硬件测温、原生 DXGI ETW 游戏帧率监测与深度内存清理。"
            : "当前为普通用户权限：部分 CPU 温度和原生 DXGI 帧率监测需要管理员权限（若已运行 RTSS/Afterburner 则可直接读取 FPS）。";
        BtnRestartAdmin.Visibility = isAdmin ? Visibility.Collapsed : Visibility.Visible;

        SelectComboByTag(CmbDisplayMode, s.DisplayMode.ToString());
        SelectComboByTag(CmbTheme, s.Theme.ToString());
        SelectComboByTag(CmbInterval, s.RefreshIntervalMs.ToString());
        SelectComboByTag(CmbDoubleClick, s.DoubleClickAction.ToString());

        // 填充网卡列表
        CmbAdapter.Items.Clear();
        var adapters = HardwareMonitorService.GetAvailableNetworkAdapters();
        foreach (var nic in adapters)
        {
            CmbAdapter.Items.Add(new ComboBoxItem
            {
                Content = nic == "ALL" ? "所有物理网卡（自动汇总）" : nic,
                Tag = nic
            });
        }
        SelectComboByTag(CmbAdapter, s.SelectedNetworkAdapter);
        if (CmbAdapter.SelectedIndex < 0 && CmbAdapter.Items.Count > 0)
            CmbAdapter.SelectedIndex = 0;

        SldOpacity.Value = s.FloatingOpacity;
        TxtOpacityVal.Text = $"{s.FloatingOpacity * 100:0}%";

        SldTaskbarOffset.Value = s.TaskbarOffsetX;
        TxtOffsetVal.Text = $"{s.TaskbarOffsetX}";

        ChkHideFullscreen.IsChecked = s.HideOnFullscreen;
        ChkLockFloating.IsChecked = s.LockFloatingPosition;

        ChkShowNetwork.IsChecked = s.ShowNetwork;
        ChkShowCpu.IsChecked = s.ShowCpuUsage;
        ChkShowMem.IsChecked = s.ShowMemoryUsage;
        ChkShowCpuTemp.IsChecked = s.ShowCpuTemp;
        ChkShowCpuFreq.IsChecked = s.ShowCpuFreq;
        ChkShowGpuTemp.IsChecked = s.ShowGpuTemp;
        ChkShowGpuUsage.IsChecked = s.ShowGpuUsage;
        ChkShowFps.IsChecked = s.ShowFps;

        TxtCustomApp.Text = s.CustomAppPath;
        PanelCustomApp.Visibility = s.DoubleClickAction == DoubleClickAction.OpenCustomApp
            ? Visibility.Visible : Visibility.Collapsed;

        ChkAutoStart.IsChecked = s.AutoStart;
        ChkAutoStartAdmin.IsChecked = s.AutoStartAsAdmin;
        ChkAutoStartAdmin.IsEnabled = s.AutoStart;

        _initializing = false;
    }

    private static void SelectComboByTag(System.Windows.Controls.ComboBox cmb, string tag)
    {
        foreach (ComboBoxItem item in cmb.Items)
        {
            if (string.Equals(item.Tag?.ToString(), tag, StringComparison.OrdinalIgnoreCase))
            {
                cmb.SelectedItem = item;
                return;
            }
        }
    }

    private static string GetSelectedTag(System.Windows.Controls.ComboBox cmb, string fallback)
    {
        return (cmb.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? fallback;
    }

    private void SaveUiToSettings()
    {
        if (_initializing) return;

        var s = _app.SettingsService.Current;
        if (Enum.TryParse<DisplayMode>(GetSelectedTag(CmbDisplayMode, "Taskbar"), out var mode))
            s.DisplayMode = mode;
        if (Enum.TryParse<ThemePreference>(GetSelectedTag(CmbTheme, "System"), out var theme))
            s.Theme = theme;
        if (int.TryParse(GetSelectedTag(CmbInterval, "1000"), out var interval))
            s.RefreshIntervalMs = interval;
        if (Enum.TryParse<DoubleClickAction>(GetSelectedTag(CmbDoubleClick, "CleanMemory"), out var dbl))
            s.DoubleClickAction = dbl;

        s.SelectedNetworkAdapter = GetSelectedTag(CmbAdapter, "ALL");
        s.FloatingOpacity = Math.Round(SldOpacity.Value, 2);
        s.TaskbarOffsetX = (int)Math.Round(SldTaskbarOffset.Value);
        s.HideOnFullscreen = ChkHideFullscreen.IsChecked == true;
        s.LockFloatingPosition = ChkLockFloating.IsChecked == true;

        s.ShowNetwork = ChkShowNetwork.IsChecked == true;
        s.ShowCpuUsage = ChkShowCpu.IsChecked == true;
        s.ShowMemoryUsage = ChkShowMem.IsChecked == true;
        s.ShowCpuTemp = ChkShowCpuTemp.IsChecked == true;
        s.ShowCpuFreq = ChkShowCpuFreq.IsChecked == true;
        s.ShowGpuTemp = ChkShowGpuTemp.IsChecked == true;
        s.ShowGpuUsage = ChkShowGpuUsage.IsChecked == true;
        s.ShowFps = ChkShowFps.IsChecked == true;
        s.CustomAppPath = TxtCustomApp.Text.Trim();

        PanelCustomApp.Visibility = s.DoubleClickAction == DoubleClickAction.OpenCustomApp
            ? Visibility.Visible : Visibility.Collapsed;

        _app.SettingsService.Save(s);
    }

    private void OnControlChanged(object sender, RoutedEventArgs e) => SaveUiToSettings();

    private void OnSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_initializing) return;
        TxtOpacityVal.Text = $"{SldOpacity.Value * 100:0}%";
        TxtOffsetVal.Text = $"{(int)Math.Round(SldTaskbarOffset.Value)}";
        SaveUiToSettings();
    }

    private void OnStartupChanged(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;

        bool enable = ChkAutoStart.IsChecked == true;
        bool asAdmin = ChkAutoStartAdmin.IsChecked == true;
        ChkAutoStartAdmin.IsEnabled = enable;

        var (success, message) = StartupService.Apply(enable, asAdmin);
        if (!success)
        {
            System.Windows.MessageBox.Show(this, message, "开机启动配置", MessageBoxButton.OK, MessageBoxImage.Warning);
            _initializing = true;
            ChkAutoStartAdmin.IsChecked = false;
            _initializing = false;
            asAdmin = false;
        }

        var s = _app.SettingsService.Current;
        s.AutoStart = enable;
        s.AutoStartAsAdmin = enable && asAdmin;
        _app.SettingsService.Save(s);
    }

    private void OnBrowseCustomAppClick(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择双击要打开的程序或快捷方式",
            Filter = "可执行文件或快捷方式|*.exe;*.lnk;*.bat;*.cmd|所有文件|*.*"
        };
        if (dlg.ShowDialog(this) == true)
        {
            TxtCustomApp.Text = dlg.FileName;
            SaveUiToSettings();
        }
    }

    private void OnRestartAdminClick(object sender, RoutedEventArgs e) => StartupService.RestartAsAdministrator();
    private void OnOpenHistoryClick(object sender, RoutedEventArgs e) => _app.ShowTrafficHistory();
    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
