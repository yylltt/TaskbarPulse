using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using LibreHardwareMonitor.Hardware;
using TaskbarPulse.Models;

namespace TaskbarPulse.Services;

/// <summary>
/// 硬件与网络实时采样服务
/// - 网速：NetworkInterface 差值汇总
/// - CPU 占用：Win32 GetSystemTimes 差值（极低开销、无计数器损坏问题）
/// - 内存占用：Win32 GlobalMemoryStatusEx
/// - CPU/GPU 温度与频率：LibreHardwareMonitorLib（兼容 Intel/AMD CPU 及 NVIDIA/AMD/Intel GPU）
/// - 游戏帧率：FpsMonitorService（RTSS + DXGI ETW）
/// </summary>
public sealed class HardwareMonitorService : IDisposable
{
    private readonly Computer _computer;
    private readonly FpsMonitorService _fpsService;
    private readonly bool _isAdmin;

    private ulong _prevIdleTime;
    private ulong _prevKernelTime;
    private ulong _prevUserTime;
    private bool _hasPrevCpuTime;

    private long _prevBytesSent;
    private long _prevBytesReceived;
    private DateTime _prevNetSampleTime = DateTime.MinValue;
    private string _prevAdapterKey = "";

    private readonly object _lock = new();
    private bool _computerOpened;

    public HardwareMonitorService()
    {
        _isAdmin = StartupService.IsAdministrator();
        _fpsService = new FpsMonitorService();

        _computer = new Computer
        {
            IsCpuEnabled = true,
            IsGpuEnabled = true,
            IsMemoryEnabled = false,
            IsMotherboardEnabled = false,
            IsControllerEnabled = false,
            IsNetworkEnabled = false,
            IsStorageEnabled = false
        };

        try
        {
            _computer.Open();
            _computerOpened = true;
        }
        catch
        {
            _computerOpened = false;
        }

        _fpsService.Start();
        // 初始化基准点，避免首次采样跳变
        _ = SampleCpuUsage();
    }

    public static List<string> GetAvailableNetworkAdapters()
    {
        var list = new List<string> { "ALL" };
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (IsPhysicalActiveAdapter(nic))
                {
                    list.Add(nic.Name);
                }
            }
        }
        catch { }
        return list;
    }

    public SystemMetrics Sample(AppSettings settings)
    {
        lock (_lock)
        {
            var metrics = new SystemMetrics
            {
                Timestamp = DateTime.Now,
                IsAdministrator = _isAdmin
            };

            // 1. CPU 占用率
            metrics.CpuUsagePercent = SampleCpuUsage();

            // 2. 内存占用
            SampleMemory(metrics);

            // 3. 网速与增量流量
            SampleNetwork(metrics, settings.SelectedNetworkAdapter);

            // 4. CPU / GPU 温度与频率
            if (_computerOpened && (settings.ShowCpuTemp || settings.ShowCpuFreq || settings.ShowGpuTemp || settings.ShowGpuUsage))
            {
                SampleHardwareSensors(metrics);
            }

            // 5. 游戏帧率
            if (settings.ShowFps)
            {
                var (fps, source, appName) = _fpsService.SampleForegroundFps();
                metrics.Fps = fps;
                metrics.FpsSource = source;
                metrics.ForegroundAppName = appName;
            }

            return metrics;
        }
    }

    private double SampleCpuUsage()
    {
        if (!GetSystemTimes(out var idle, out var kernel, out var user))
            return 0;

        ulong idleNow = FileTimeToUInt64(idle);
        ulong kernelNow = FileTimeToUInt64(kernel);
        ulong userNow = FileTimeToUInt64(user);

        if (!_hasPrevCpuTime)
        {
            _prevIdleTime = idleNow;
            _prevKernelTime = kernelNow;
            _prevUserTime = userNow;
            _hasPrevCpuTime = true;
            return 0;
        }

        ulong idleDiff = idleNow - _prevIdleTime;
        ulong kernelDiff = kernelNow - _prevKernelTime;
        ulong userDiff = userNow - _prevUserTime;

        _prevIdleTime = idleNow;
        _prevKernelTime = kernelNow;
        _prevUserTime = userNow;

        ulong total = kernelDiff + userDiff;
        if (total == 0) return 0;

        double usage = (double)(total - idleDiff) / total * 100.0;
        return Math.Clamp(usage, 0, 100);
    }

    private static void SampleMemory(SystemMetrics metrics)
    {
        var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (GlobalMemoryStatusEx(ref mem))
        {
            metrics.MemoryTotalBytes = mem.ullTotalPhys;
            metrics.MemoryUsedBytes = mem.ullTotalPhys - mem.ullAvailPhys;
            metrics.MemoryUsagePercent = mem.ullTotalPhys > 0
                ? (double)metrics.MemoryUsedBytes / mem.ullTotalPhys * 100.0
                : mem.dwMemoryLoad;
        }
    }

    private void SampleNetwork(SystemMetrics metrics, string selectedAdapter)
    {
        long totalSent = 0;
        long totalReceived = 0;

        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (!IsPhysicalActiveAdapter(nic)) continue;
                if (!string.Equals(selectedAdapter, "ALL", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(nic.Name, selectedAdapter, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var stats = nic.GetIPv4Statistics();
                totalSent += stats.BytesSent;
                totalReceived += stats.BytesReceived;
            }
        }
        catch { }

        var now = DateTime.UtcNow;
        if (_prevNetSampleTime == DateTime.MinValue || _prevAdapterKey != selectedAdapter)
        {
            _prevBytesSent = totalSent;
            _prevBytesReceived = totalReceived;
            _prevNetSampleTime = now;
            _prevAdapterKey = selectedAdapter;
            return;
        }

        double seconds = (now - _prevNetSampleTime).TotalSeconds;
        if (seconds < 0.05) return;

        long deltaSent = Math.Max(0, totalSent - _prevBytesSent);
        long deltaRecv = Math.Max(0, totalReceived - _prevBytesReceived);

        // 防止网卡重连或休眠唤醒导致异常超大跳变（单次超过 10GB 丢弃）
        if (deltaSent > 10L * 1024 * 1024 * 1024) deltaSent = 0;
        if (deltaRecv > 10L * 1024 * 1024 * 1024) deltaRecv = 0;

        metrics.DeltaUploadBytes = deltaSent;
        metrics.DeltaDownloadBytes = deltaRecv;
        metrics.UploadBytesPerSec = deltaSent / seconds;
        metrics.DownloadBytesPerSec = deltaRecv / seconds;

        _prevBytesSent = totalSent;
        _prevBytesReceived = totalReceived;
        _prevNetSampleTime = now;
    }

    private static bool IsPhysicalActiveAdapter(NetworkInterface nic)
    {
        if (nic.OperationalStatus != OperationalStatus.Up) return false;
        if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
            return false;

        var desc = nic.Description;
        if (desc.Contains("Virtual", StringComparison.OrdinalIgnoreCase) ||
            desc.Contains("Hyper-V", StringComparison.OrdinalIgnoreCase) ||
            desc.Contains("Loopback", StringComparison.OrdinalIgnoreCase) ||
            desc.Contains("Pseudo", StringComparison.OrdinalIgnoreCase) ||
            desc.Contains("WSL", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        return true;
    }

    private void SampleHardwareSensors(SystemMetrics metrics)
    {
        try
        {
            foreach (var hw in _computer.Hardware)
            {
                hw.Update();

                if (hw.HardwareType == HardwareType.Cpu)
                {
                    metrics.CpuName = hw.Name;
                    double? pkgTemp = null;
                    double? fallbackTemp = null;
                    double maxClock = 0;

                    foreach (var s in hw.Sensors)
                    {
                        if (!s.Value.HasValue) continue;
                        var val = s.Value.Value;

                        if (s.SensorType == SensorType.Temperature && val > 0 && val < 130)
                        {
                            if (s.Name.Contains("Package", StringComparison.OrdinalIgnoreCase) ||
                                s.Name.Contains("Tctl", StringComparison.OrdinalIgnoreCase) ||
                                s.Name.Contains("Core Average", StringComparison.OrdinalIgnoreCase))
                            {
                                pkgTemp = val;
                            }
                            else if (fallbackTemp == null)
                            {
                                fallbackTemp = val;
                            }
                        }
                        else if (s.SensorType == SensorType.Clock &&
                                 s.Name.Contains("Core", StringComparison.OrdinalIgnoreCase) &&
                                 val > maxClock)
                        {
                            maxClock = val;
                        }
                    }

                    metrics.CpuTempCelsius = pkgTemp ?? fallbackTemp;
                    if (maxClock > 100) metrics.CpuFreqMhz = maxClock;
                }
                else if (hw.HardwareType is HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel)
                {
                    // 优先选择独立显卡（NVIDIA/AMD 优先于核显）
                    bool isDiscrete = hw.HardwareType is HardwareType.GpuNvidia or HardwareType.GpuAmd;
                    if (!isDiscrete && metrics.GpuTempCelsius.HasValue) continue;

                    double? gpuTemp = null;
                    double? gpuLoad = null;
                    double? gpuClock = null;

                    foreach (var s in hw.Sensors)
                    {
                        if (!s.Value.HasValue) continue;
                        var val = s.Value.Value;

                        if (s.SensorType == SensorType.Temperature && val > 0 && val < 130)
                        {
                            if (s.Name.Contains("Core", StringComparison.OrdinalIgnoreCase) || gpuTemp == null)
                                gpuTemp = val;
                        }
                        else if (s.SensorType == SensorType.Load &&
                                 s.Name.Contains("Core", StringComparison.OrdinalIgnoreCase))
                        {
                            gpuLoad = val;
                        }
                        else if (s.SensorType == SensorType.Clock &&
                                 s.Name.Contains("Core", StringComparison.OrdinalIgnoreCase))
                        {
                            gpuClock = val;
                        }
                    }

                    if (gpuTemp.HasValue || gpuLoad.HasValue)
                    {
                        metrics.GpuName = hw.Name;
                        metrics.GpuTempCelsius = gpuTemp;
                        metrics.GpuUsagePercent = gpuLoad;
                        metrics.GpuFreqMhz = gpuClock;
                    }
                }
            }
        }
        catch { }
    }

    public static string FormatSpeed(double bytesPerSec)
    {
        if (bytesPerSec < 1024) return $"{bytesPerSec:0} B/s";
        if (bytesPerSec < 1024 * 1024) return $"{bytesPerSec / 1024.0:0.0} KB/s";
        if (bytesPerSec < 1024.0 * 1024 * 1024) return $"{bytesPerSec / (1024.0 * 1024.0):0.00} MB/s";
        return $"{bytesPerSec / (1024.0 * 1024.0 * 1024.0):0.00} GB/s";
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024L * 1024) return $"{bytes / 1024.0:0.0} KB";
        if (bytes < 1024L * 1024 * 1024) return $"{bytes / (1024.0 * 1024.0):0.0} MB";
        if (bytes < 1024L * 1024 * 1024 * 1024) return $"{bytes / (1024.0 * 1024.0 * 1024.0):0.00} GB";
        return $"{bytes / (1024.0 * 1024.0 * 1024.0 * 1024.0):0.00} TB";
    }

    public void Dispose()
    {
        _fpsService.Dispose();
        if (_computerOpened)
        {
            try { _computer.Close(); } catch { }
            _computerOpened = false;
        }
    }

    #region Win32 P/Invoke

    [StructLayout(LayoutKind.Sequential)]
    private struct FILETIME
    {
        public uint dwLowDateTime;
        public uint dwHighDateTime;
    }

    private static ulong FileTimeToUInt64(FILETIME ft) =>
        ((ulong)ft.dwHighDateTime << 32) | ft.dwLowDateTime;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemTimes(out FILETIME lpIdleTime, out FILETIME lpKernelTime, out FILETIME lpUserTime);

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    #endregion
}
