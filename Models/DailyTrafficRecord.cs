namespace TaskbarPulse.Models;

/// <summary>
/// 单日流量记录
/// </summary>
public class DailyTrafficRecord
{
    /// <summary>日期字符串，格式 yyyy-MM-dd</summary>
    public string Date { get; set; } = "";
    public long UploadBytes { get; set; }
    public long DownloadBytes { get; set; }

    public long TotalBytes => UploadBytes + DownloadBytes;
}

/// <summary>
/// 历史流量分组维度
/// </summary>
public enum TrafficGroupBy
{
    Day,
    Week,
    Month,
    Year
}

/// <summary>
/// 历史流量进度条缩放比例
/// </summary>
public enum TrafficScaleMode
{
    /// <summary>均衡比例（结合中位数与峰值自适应，兼顾大小流量可视性）</summary>
    Balanced,
    /// <summary>线性比例</summary>
    Linear,
    /// <summary>对数比例</summary>
    Logarithmic
}

/// <summary>
/// 聚合后的单条统计项（用于列表展示）
/// </summary>
public class TrafficSummaryItem
{
    public string Label { get; set; } = "";
    public DateTime SortKey { get; set; }
    public long UploadBytes { get; set; }
    public long DownloadBytes { get; set; }
    public long TotalBytes => UploadBytes + DownloadBytes;

    /// <summary>归一化后的条形长度比例 [0.0, 1.0]</summary>
    public double BarRatio { get; set; }
    public double UploadRatio { get; set; }
    public double DownloadRatio { get; set; }
}
