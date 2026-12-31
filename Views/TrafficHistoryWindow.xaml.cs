using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TaskbarPulse.Models;
using TaskbarPulse.Services;
using MediaColor = System.Windows.Media.Color;

namespace TaskbarPulse.Views;

public partial class TrafficHistoryWindow : Window
{
    private readonly App _app;
    private bool _isCalendarMode;
    private int _calYear = DateTime.Now.Year;
    private int _calMonth = DateTime.Now.Month;

    public TrafficHistoryWindow(App app)
    {
        InitializeComponent();
        _app = app;

        Loaded += (_, _) =>
        {
            ThemeService.ApplyWindowChrome(this, _app.ThemeService.IsDarkTheme);
            RenderCurrentView();
        };
    }

    private void RenderCurrentView()
    {
        if (!IsLoaded) return;

        if (_isCalendarMode)
            RenderCalendar();
        else
            RenderList();
    }

    private void RenderList()
    {
        var groupTag = (CmbGroupBy.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Day";
        var scaleTag = (CmbScale.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Balanced";

        Enum.TryParse<TrafficGroupBy>(groupTag, out var groupBy);
        Enum.TryParse<TrafficScaleMode>(scaleTag, out var scaleMode);

        var items = _app.TrafficHistoryService.GetSummary(groupBy, scaleMode);
        ListRowsPanel.Children.Clear();

        if (items.Count == 0)
        {
            ListRowsPanel.Children.Add(new TextBlock
            {
                Text = "暂无流量历史记录，程序运行后会自动累计。",
                Foreground = (System.Windows.Media.Brush)FindResource("TextSecondaryBrush"),
                Margin = new Thickness(0, 24, 0, 0),
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center
            });
            TxtFooterSummary.Text = "共 0 条记录";
            return;
        }

        var dlBrush = (System.Windows.Media.Brush)FindResource("DownloadBrush");
        var ulBrush = (System.Windows.Media.Brush)FindResource("UploadBrush");
        var secondaryBrush = (System.Windows.Media.Brush)FindResource("TextSecondaryBrush");
        var borderBrush = (System.Windows.Media.Brush)FindResource("BorderSubtleBrush");

        long sumUp = 0, sumDown = 0;

        foreach (var item in items)
        {
            sumUp += item.UploadBytes;
            sumDown += item.DownloadBytes;

            var row = new Grid { Margin = new Thickness(0, 5, 0, 5) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(155) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(95) });

            var lbl = new TextBlock
            {
                Text = item.Label,
                FontSize = 12.5,
                FontFamily = new System.Windows.Media.FontFamily("Consolas, Segoe UI"),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(lbl, 0);
            row.Children.Add(lbl);

            // 比例条容器
            var barTrack = new Border
            {
                Height = 10,
                CornerRadius = new CornerRadius(5),
                Background = borderBrush,
                Margin = new Thickness(0, 0, 12, 0),
                VerticalAlignment = VerticalAlignment.Center,
                ClipToBounds = true
            };

            var barGrid = new Grid();
            barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(item.DownloadRatio, GridUnitType.Star) });
            barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(item.UploadRatio, GridUnitType.Star) });
            barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0, 1.0 - item.BarRatio), GridUnitType.Star) });

            var dlBar = new Border { Background = dlBrush };
            Grid.SetColumn(dlBar, 0);
            barGrid.Children.Add(dlBar);

            var ulBar = new Border { Background = ulBrush };
            Grid.SetColumn(ulBar, 1);
            barGrid.Children.Add(ulBar);

            barTrack.Child = barGrid;
            Grid.SetColumn(barTrack, 1);
            row.Children.Add(barTrack);

            var upTxt = new TextBlock
            {
                Text = HardwareMonitorService.FormatBytes(item.UploadBytes),
                FontSize = 12,
                Foreground = secondaryBrush,
                FontFamily = new System.Windows.Media.FontFamily("Consolas, Segoe UI"),
                TextAlignment = TextAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(upTxt, 2);
            row.Children.Add(upTxt);

            var dlTxt = new TextBlock
            {
                Text = HardwareMonitorService.FormatBytes(item.DownloadBytes),
                FontSize = 12,
                Foreground = secondaryBrush,
                FontFamily = new System.Windows.Media.FontFamily("Consolas, Segoe UI"),
                TextAlignment = TextAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(dlTxt, 3);
            row.Children.Add(dlTxt);

            var totalTxt = new TextBlock
            {
                Text = HardwareMonitorService.FormatBytes(item.TotalBytes),
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                FontFamily = new System.Windows.Media.FontFamily("Consolas, Segoe UI"),
                TextAlignment = TextAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(totalTxt, 4);
            row.Children.Add(totalTxt);

            ListRowsPanel.Children.Add(row);
        }

        TxtFooterSummary.Text =
            $"共 {items.Count} 条记录   |   总上传：{HardwareMonitorService.FormatBytes(sumUp)}   总下载：{HardwareMonitorService.FormatBytes(sumDown)}   合计：{HardwareMonitorService.FormatBytes(sumUp + sumDown)}";
    }

    private void RenderCalendar()
    {
        TxtCalendarMonth.Text = $"{_calYear} 年 {_calMonth:00} 月";
        CalendarGrid.Children.Clear();

        var monthRecords = _app.TrafficHistoryService.GetMonthRecords(_calYear, _calMonth);
        long maxDayBytes = monthRecords.Values.Select(r => r.TotalBytes).DefaultIfEmpty(0).Max();

        var firstDay = new DateOnly(_calYear, _calMonth, 1);
        int daysInMonth = DateTime.DaysInMonth(_calYear, _calMonth);
        int startCol = ((int)firstDay.DayOfWeek + 6) % 7; // 周一 = 0

        bool isDark = _app.ThemeService.IsDarkTheme;
        var today = DateOnly.FromDateTime(DateTime.Now);
        var accentBrush = (System.Windows.Media.Brush)FindResource("AccentBrush");
        var borderBrush = (System.Windows.Media.Brush)FindResource("BorderSubtleBrush");

        long monthUp = 0, monthDown = 0;

        for (int cell = 0; cell < 42; cell++)
        {
            int dayNum = cell - startCol + 1;
            var border = new Border
            {
                Margin = new Thickness(3),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(6, 5, 6, 5),
                BorderThickness = new Thickness(1),
                BorderBrush = borderBrush
            };

            if (dayNum >= 1 && dayNum <= daysInMonth)
            {
                var date = new DateOnly(_calYear, _calMonth, dayNum);
                monthRecords.TryGetValue(date, out var rec);

                if (rec != null && rec.TotalBytes > 0)
                {
                    monthUp += rec.UploadBytes;
                    monthDown += rec.DownloadBytes;
                    double intensity = maxDayBytes > 0 ? Math.Clamp(Math.Pow((double)rec.TotalBytes / maxDayBytes, 0.55), 0.15, 1.0) : 0.2;
                    byte alpha = (byte)(intensity * (isDark ? 120 : 95));
                    border.Background = new SolidColorBrush(MediaColor.FromArgb(alpha, 0x00, 0x8C, 0xF0));
                    border.ToolTip = $"{date:yyyy-MM-dd}\n上传：{HardwareMonitorService.FormatBytes(rec.UploadBytes)}\n下载：{HardwareMonitorService.FormatBytes(rec.DownloadBytes)}\n总计：{HardwareMonitorService.FormatBytes(rec.TotalBytes)}";
                }

                if (date == today)
                {
                    border.BorderBrush = accentBrush;
                    border.BorderThickness = new Thickness(1.5);
                }

                var sp = new StackPanel();
                sp.Children.Add(new TextBlock
                {
                    Text = dayNum.ToString(),
                    FontSize = 12,
                    FontWeight = date == today ? FontWeights.Bold : FontWeights.Normal
                });

                if (rec != null && rec.TotalBytes > 0)
                {
                    sp.Children.Add(new TextBlock
                    {
                        Text = HardwareMonitorService.FormatBytes(rec.TotalBytes),
                        FontSize = 10.5,
                        Margin = new Thickness(0, 4, 0, 0),
                        FontFamily = new System.Windows.Media.FontFamily("Consolas, Segoe UI"),
                        Opacity = 0.9
                    });
                }

                border.Child = sp;
            }
            else
            {
                border.Opacity = 0.2;
            }

            CalendarGrid.Children.Add(border);
        }

        TxtFooterSummary.Text =
            $"{_calYear}年{_calMonth}月汇总   |   上传：{HardwareMonitorService.FormatBytes(monthUp)}   下载：{HardwareMonitorService.FormatBytes(monthDown)}   合计：{HardwareMonitorService.FormatBytes(monthUp + monthDown)}";
    }

    private void OnListViewClick(object sender, RoutedEventArgs e)
    {
        _isCalendarMode = false;
        ListViewHost.Visibility = Visibility.Visible;
        CalendarViewHost.Visibility = Visibility.Collapsed;
        PanelListControls.Visibility = Visibility.Visible;
        PanelCalendarControls.Visibility = Visibility.Collapsed;
        BtnListView.Style = (Style)FindResource("FluentAccentButtonStyle");
        BtnCalendarView.Style = (Style)FindResource("FluentButtonStyle");
        RenderCurrentView();
    }

    private void OnCalendarViewClick(object sender, RoutedEventArgs e)
    {
        _isCalendarMode = true;
        ListViewHost.Visibility = Visibility.Collapsed;
        CalendarViewHost.Visibility = Visibility.Visible;
        PanelListControls.Visibility = Visibility.Collapsed;
        PanelCalendarControls.Visibility = Visibility.Visible;
        BtnCalendarView.Style = (Style)FindResource("FluentAccentButtonStyle");
        BtnListView.Style = (Style)FindResource("FluentButtonStyle");
        RenderCurrentView();
    }

    private void OnFilterChanged(object sender, SelectionChangedEventArgs e) => RenderCurrentView();

    private void OnPrevMonthClick(object sender, RoutedEventArgs e)
    {
        var dt = new DateTime(_calYear, _calMonth, 1).AddMonths(-1);
        _calYear = dt.Year;
        _calMonth = dt.Month;
        RenderCalendar();
    }

    private void OnNextMonthClick(object sender, RoutedEventArgs e)
    {
        var dt = new DateTime(_calYear, _calMonth, 1).AddMonths(1);
        _calYear = dt.Year;
        _calMonth = dt.Month;
        RenderCalendar();
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e) => RenderCurrentView();
}
