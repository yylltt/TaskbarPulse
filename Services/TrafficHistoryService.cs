using System.Globalization;
using System.IO;
using System.Text.Json;
using TaskbarPulse.Models;

namespace TaskbarPulse.Services;

/// <summary>
/// 历史流量持久化与聚合统计服务（支持日/周/月/年汇总与均衡/线性/对数缩放比例）
/// </summary>
public class TrafficHistoryService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly string _filePath;
    private readonly object _lock = new();
    private readonly Dictionary<string, DailyTrafficRecord> _records = new();
    private DateTime _lastFlushTime = DateTime.UtcNow;
    private bool _dirty;

    public TrafficHistoryService(string dataDirectory)
    {
        _filePath = Path.Combine(dataDirectory, "traffic_history.json");
        Load();
    }

    private void Load()
    {
        lock (_lock)
        {
            try
            {
                if (!File.Exists(_filePath)) return;
                var json = File.ReadAllText(_filePath);
                var list = JsonSerializer.Deserialize<List<DailyTrafficRecord>>(json);
                if (list == null) return;
                foreach (var rec in list)
                {
                    if (!string.IsNullOrWhiteSpace(rec.Date))
                    {
                        _records[rec.Date] = rec;
                    }
                }
            }
            catch { }
        }
    }

    public void AddTraffic(long uploadBytes, long downloadBytes)
    {
        if (uploadBytes <= 0 && downloadBytes <= 0) return;

        var today = DateTime.Now.ToString("yyyy-MM-dd");
        lock (_lock)
        {
            if (!_records.TryGetValue(today, out var rec))
            {
                rec = new DailyTrafficRecord { Date = today };
                _records[today] = rec;
            }

            rec.UploadBytes += uploadBytes;
            rec.DownloadBytes += downloadBytes;
            _dirty = true;

            if ((DateTime.UtcNow - _lastFlushTime).TotalSeconds >= 30)
            {
                FlushCore();
            }
        }
    }

    public DailyTrafficRecord GetTodayRecord()
    {
        var today = DateTime.Now.ToString("yyyy-MM-dd");
        lock (_lock)
        {
            if (_records.TryGetValue(today, out var rec))
            {
                return new DailyTrafficRecord
                {
                    Date = rec.Date,
                    UploadBytes = rec.UploadBytes,
                    DownloadBytes = rec.DownloadBytes
                };
            }
            return new DailyTrafficRecord { Date = today };
        }
    }

    public Dictionary<DateOnly, DailyTrafficRecord> GetMonthRecords(int year, int month)
    {
        var result = new Dictionary<DateOnly, DailyTrafficRecord>();
        lock (_lock)
        {
            foreach (var rec in _records.Values)
            {
                if (DateOnly.TryParseExact(rec.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
                {
                    if (d.Year == year && d.Month == month)
                    {
                        result[d] = new DailyTrafficRecord
                        {
                            Date = rec.Date,
                            UploadBytes = rec.UploadBytes,
                            DownloadBytes = rec.DownloadBytes
                        };
                    }
                }
            }
        }
        return result;
    }

    public List<TrafficSummaryItem> GetSummary(TrafficGroupBy groupBy, TrafficScaleMode scaleMode)
    {
        List<DailyTrafficRecord> snapshot;
        lock (_lock)
        {
            snapshot = _records.Values
                .Select(r => new DailyTrafficRecord
                {
                    Date = r.Date,
                    UploadBytes = r.UploadBytes,
                    DownloadBytes = r.DownloadBytes
                })
                .ToList();
        }

        var grouped = new Dictionary<string, TrafficSummaryItem>();

        foreach (var rec in snapshot)
        {
            if (!DateTime.TryParseExact(rec.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
                continue;

            string key;
            DateTime sortKey;
            switch (groupBy)
            {
                case TrafficGroupBy.Week:
                    int diff = (7 + (dt.DayOfWeek - DayOfWeek.Monday)) % 7;
                    var monday = dt.AddDays(-diff).Date;
                    var sunday = monday.AddDays(6);
                    key = $"{monday:yyyy-MM-dd} ~ {sunday:MM-dd}";
                    sortKey = monday;
                    break;
                case TrafficGroupBy.Month:
                    key = dt.ToString("yyyy-MM");
                    sortKey = new DateTime(dt.Year, dt.Month, 1);
                    break;
                case TrafficGroupBy.Year:
                    key = dt.ToString("yyyy 年");
                    sortKey = new DateTime(dt.Year, 1, 1);
                    break;
                default:
                    key = dt.ToString("yyyy-MM-dd");
                    sortKey = dt.Date;
                    break;
            }

            if (!grouped.TryGetValue(key, out var item))
            {
                item = new TrafficSummaryItem { Label = key, SortKey = sortKey };
                grouped[key] = item;
            }

            item.UploadBytes += rec.UploadBytes;
            item.DownloadBytes += rec.DownloadBytes;
        }

        var items = grouped.Values.OrderByDescending(i => i.SortKey).ToList();
        ApplyScale(items, scaleMode);
        return items;
    }

    /// <summary>
    /// 均衡 / 线性 / 对数 比例计算
    /// </summary>
    public static void ApplyScale(List<TrafficSummaryItem> items, TrafficScaleMode scaleMode)
    {
        if (items.Count == 0) return;

        var nonZero = items.Select(i => (double)i.TotalBytes).Where(v => v > 0).OrderBy(v => v).ToList();
        if (nonZero.Count == 0) return;

        double maxVal = nonZero[^1];
        double median = nonZero[nonZero.Count / 2];

        foreach (var item in items)
        {
            double val = item.TotalBytes;
            if (val <= 0)
            {
                item.BarRatio = 0;
                item.UploadRatio = 0;
                item.DownloadRatio = 0;
                continue;
            }

            double ratio = scaleMode switch
            {
                TrafficScaleMode.Linear => val / maxVal,
                TrafficScaleMode.Logarithmic => Math.Log10(val + 1) / Math.Log10(maxVal + 1),
                // 均衡比例：以中位数和峰值构造平滑幂次曲线，让小流量也能清晰对比，同时保留大流量差距
                _ => ComputeBalancedRatio(val, median, maxVal)
            };

            item.BarRatio = Math.Clamp(ratio, 0.02, 1.0);
            item.DownloadRatio = item.BarRatio * ((double)item.DownloadBytes / val);
            item.UploadRatio = item.BarRatio * ((double)item.UploadBytes / val);
        }
    }

    private static double ComputeBalancedRatio(double value, double median, double maxVal)
    {
        if (maxVal <= 0) return 0;
        double linear = value / maxVal;
        double skew = median > 0 ? maxVal / median : 1.0;
        // 峰中比越大，指数越小（趋近于开方/立方根），防止单日超大流量压扁其他天
        double gamma = skew <= 2.0 ? 1.0 : Math.Clamp(1.0 / Math.Log2(skew), 0.32, 0.85);
        return Math.Pow(linear, gamma);
    }

    public void Flush()
    {
        lock (_lock)
        {
            if (_dirty) FlushCore();
        }
    }

    private void FlushCore()
    {
        try
        {
            var list = _records.Values.OrderBy(r => r.Date).ToList();
            var json = JsonSerializer.Serialize(list, JsonOptions);
            var tmp = _filePath + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, _filePath, overwrite: true);
            _dirty = false;
            _lastFlushTime = DateTime.UtcNow;
        }
        catch { }
    }
}
