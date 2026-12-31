namespace TaskbarPulse.Models;

/// <summary>
/// 单次实时硬件与网络采样快照
/// </summary>
public class SystemMetrics
{
    public DateTime Timestamp { get; set; } = DateTime.Now;

    // 网速（字节/秒）
    public double UploadBytesPerSec { get; set; }
    public double DownloadBytesPerSec { get; set; }

    // 本次采样周期内新增流量（字节）
    public long DeltaUploadBytes { get; set; }
    public long DeltaDownloadBytes { get; set; }

    // CPU
    public double CpuUsagePercent { get; set; }
    public double? CpuTempCelsius { get; set; }
    public double? CpuFreqMhz { get; set; }
    public string CpuName { get; set; } = "";

    // 内存
    public double MemoryUsagePercent { get; set; }
    public ulong MemoryUsedBytes { get; set; }
    public ulong MemoryTotalBytes { get; set; }

    // GPU
    public double? GpuTempCelsius { get; set; }
    public double? GpuUsagePercent { get; set; }
    public double? GpuFreqMhz { get; set; }
    public string GpuName { get; set; } = "";

    // 游戏帧率 (FPS)
    public double? Fps { get; set; }
    public string FpsSource { get; set; } = "";
    public string ForegroundAppName { get; set; } = "";

    // 权限状态提示
    public bool IsAdministrator { get; set; }
}
