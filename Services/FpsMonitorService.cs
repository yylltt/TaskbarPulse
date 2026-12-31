using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;

namespace TaskbarPulse.Services;

/// <summary>
/// 无侵入游戏帧率监测服务（反作弊安全，零 DLL 注入）
/// 引擎 1：优先读取 RTSS (RivaTuner / MSI Afterburner) 共享内存（无需管理员）
/// 引擎 2：原生 Windows ETW 订阅 Microsoft-Windows-DXGI Present 事件（PresentMon 原理，需管理员）
/// </summary>
public sealed class FpsMonitorService : IDisposable
{
    // Microsoft-Windows-DXGI Provider GUID
    private static readonly Guid DxgiProviderGuid = new("CA11C036-0102-4A2D-A6AD-F03CFED5D3C9");
    private const string EtwSessionName = "TaskbarPulse_DXGI_FPS_Session";
    private const ushort DxgiPresentStartEventId = 42;

    private readonly ConcurrentDictionary<uint, ConcurrentQueue<long>> _processFrameTimestamps = new();
    private readonly long _qpcFrequency;
    private ulong _sessionHandle;
    private ulong _traceHandle;
    private Thread? _etwThread;
    private volatile bool _running;
    private volatile bool _etwActive;

    // 防止 GC 回收回调委托
    private EventRecordCallback? _eventCallback;

    public bool IsEtwActive => _etwActive;

    public FpsMonitorService()
    {
        QueryPerformanceFrequency(out _qpcFrequency);
        if (_qpcFrequency <= 0) _qpcFrequency = 10_000_000;
    }

    public void Start()
    {
        if (_running) return;
        _running = true;

        // 仅在管理员模式下启动 ETW 实时会话（非管理员时自动依赖 RTSS 共享内存）
        if (StartupService.IsAdministrator())
        {
            StartEtwSession();
        }
    }

    /// <summary>
    /// 获取当前前台窗口进程的实时帧率
    /// </summary>
    public (double? Fps, string Source, string AppName) SampleForegroundFps()
    {
        uint fgPid = GetForegroundProcessId(out string appName);

        // 1. 优先尝试 RTSS 共享内存（若系统正在运行 MSI Afterburner / RTSS）
        var rtssFps = TryReadRtssFps(fgPid);
        if (rtssFps.HasValue && rtssFps.Value > 0.5)
        {
            return (rtssFps.Value, "RTSS", appName);
        }

        // 2. 使用原生 ETW DXGI Present 统计
        if (_etwActive && fgPid != 0)
        {
            QueryPerformanceCounter(out long nowQpc);
            long nowFileTime = DateTime.UtcNow.ToFileTimeUtc();

            if (_processFrameTimestamps.TryGetValue(fgPid, out var queue) && !queue.IsEmpty)
            {
                // 保留最近 3.5 秒内的帧（兼容 ETW FlushTimer 1 秒缓冲刷新延迟）
                while (queue.TryPeek(out long ts))
                {
                    bool isFt = ts > 1_000_000_000_000_000L;
                    long freq = isFt ? 10_000_000L : _qpcFrequency;
                    long now = isFt ? nowFileTime : nowQpc;
                    long age = now - ts;

                    if (age > freq * 35 / 10 || age < -freq * 2)
                        queue.TryDequeue(out _);
                    else
                        break;
                }

                var snapshot = queue.ToArray();
                if (snapshot.Length >= 2)
                {
                    long latestTs = snapshot[^1];
                    bool isFt = latestTs > 1_000_000_000_000_000L;
                    long freq = isFt ? 10_000_000L : _qpcFrequency;
                    long now = isFt ? nowFileTime : nowQpc;

                    // 如果最新一帧距离现在超过 2.5 秒，说明已停止渲染
                    if ((now - latestTs) <= freq * 25 / 10)
                    {
                        // 以最新一帧为右端点取 1 秒滑动窗口，不受 ETW 缓冲刷新延迟影响
                        long windowStart = latestTs - freq;
                        int countInWindow = 0;
                        long firstInWindow = latestTs;

                        for (int i = snapshot.Length - 1; i >= 0; i--)
                        {
                            long t = snapshot[i];
                            if (t < windowStart) break;
                            firstInWindow = t;
                            countInWindow++;
                        }

                        if (countInWindow >= 2)
                        {
                            double spanSec = (double)(latestTs - firstInWindow) / freq;
                            double fps = spanSec >= 0.15
                                ? (countInWindow - 1) / spanSec
                                : countInWindow;

                            if (fps >= 1 && fps <= 2000)
                            {
                                return (Math.Round(fps, 0), "DXGI ETW", appName);
                            }
                        }
                    }
                }
            }

            // 定期清理不活跃进程队列，避免内存增长
            if (_processFrameTimestamps.Count > 32)
            {
                foreach (var kv in _processFrameTimestamps)
                {
                    if (kv.Key != fgPid && kv.Value.IsEmpty)
                    {
                        _processFrameTimestamps.TryRemove(kv.Key, out _);
                    }
                }
            }
        }

        return (null, _etwActive ? "DXGI ETW" : "需管理员/RTSS", appName);
    }

    private static uint GetForegroundProcessId(out string appName)
    {
        appName = "";
        IntPtr hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return 0;

        _ = GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0) return 0;

        try
        {
            using var proc = Process.GetProcessById((int)pid);
            appName = proc.ProcessName;
        }
        catch { }

        return pid;
    }

    /// <summary>
    /// 读取 RivaTuner Statistics Server (RTSSSharedMemoryV2) 共享内存中的实时帧率
    /// </summary>
    private static double? TryReadRtssFps(uint targetPid)
    {
        try
        {
            using var mmf = MemoryMappedFile.OpenExisting("RTSSSharedMemoryV2", MemoryMappedFileRights.Read);
            using var accessor = mmf.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);

            uint signature = accessor.ReadUInt32(0);
            if (signature != 0x52545353) // "RTSS"
                return null;

            uint appEntrySize = accessor.ReadUInt32(8);
            uint appArrOffset = accessor.ReadUInt32(12);
            uint appArrSize = accessor.ReadUInt32(16);

            if (appEntrySize < 280 || appArrSize == 0 || appArrSize > 256)
                return null;

            double? fallbackMaxFps = null;
            uint nowTick = (uint)Environment.TickCount;

            for (uint i = 0; i < appArrSize; i++)
            {
                long offset = appArrOffset + (long)i * appEntrySize;
                uint pid = accessor.ReadUInt32(offset);
                if (pid == 0) continue;

                // RTSS_SHARED_MEMORY_APP_ENTRY 布局：
                // 0: dwProcessID (4)
                // 4: szName[260] (260)
                // 264: dwFlags (4)
                // 268: dwTime0 (4)
                // 272: dwTime1 (4)
                // 276: dwFrames (4)
                // 280: dwFrameTime (4, 微秒)
                uint time1 = accessor.ReadUInt32(offset + 272);
                uint frames = accessor.ReadUInt32(offset + 276);
                uint time0 = accessor.ReadUInt32(offset + 268);

                // 过滤掉 2 秒内未更新的过期条目
                if (unchecked(nowTick - time1) > 2000) continue;

                double fps = 0;
                uint dt = unchecked(time1 - time0);
                if (dt > 0 && frames > 0)
                {
                    fps = frames * 1000.0 / dt;
                }
                else
                {
                    uint frameTimeUs = accessor.ReadUInt32(offset + 280);
                    if (frameTimeUs > 0)
                        fps = 1_000_000.0 / frameTimeUs;
                }

                if (fps <= 0.5 || fps > 2000) continue;

                if (pid == targetPid)
                    return Math.Round(fps, 0);

                if (fallbackMaxFps == null || fps > fallbackMaxFps)
                    fallbackMaxFps = Math.Round(fps, 0);
            }

            return fallbackMaxFps;
        }
        catch
        {
            return null;
        }
    }

    private void StartEtwSession()
    {
        try
        {
            // 先停止可能残留的同名会话
            StopExistingSessionByName();

            int propsSize = Marshal.SizeOf<EVENT_TRACE_PROPERTIES>() + (EtwSessionName.Length + 1) * 2;
            IntPtr propsPtr = Marshal.AllocHGlobal(propsSize);
            try
            {
                ZeroMemory(propsPtr, propsSize);
                var props = new EVENT_TRACE_PROPERTIES
                {
                    Wnode = new WNODE_HEADER
                    {
                        BufferSize = (uint)propsSize,
                        Flags = 0x00020000, // WNODE_FLAG_TRACED_GUID
                        ClientContext = 1   // QPC 时钟
                    },
                    LogFileMode = 0x00000100, // EVENT_TRACE_REAL_TIME_MODE
                    LoggerNameOffset = (uint)Marshal.SizeOf<EVENT_TRACE_PROPERTIES>(),
                    BufferSize = 16,
                    MinimumBuffers = 2,
                    MaximumBuffers = 16,
                    FlushTimer = 1
                };
                Marshal.StructureToPtr(props, propsPtr, false);

                uint status = StartTraceW(out _sessionHandle, EtwSessionName, propsPtr);
                if (status != 0)
                    return;

                Guid provider = DxgiProviderGuid;
                status = EnableTraceEx2(
                    _sessionHandle,
                    ref provider,
                    1, // EVENT_CONTROL_CODE_ENABLE_PROVIDER
                    4, // TRACE_LEVEL_INFORMATION
                    0xFFFFFFFFFFFFFFFF,
                    0,
                    0,
                    IntPtr.Zero);

                if (status != 0)
                {
                    StopEtwSession();
                    return;
                }

                _eventCallback = OnEtwEventRecord;
                var logFile = new EVENT_TRACE_LOGFILEW
                {
                    LoggerName = EtwSessionName,
                    // REAL_TIME (0x100) | EVENT_RECORD (0x10000000) | RAW_TIMESTAMP (0x1000，保持 QPC 原始时间戳)
                    ProcessTraceMode = 0x00000100 | 0x10000000 | 0x00001000,
                    EventRecordCallback = _eventCallback
                };

                _traceHandle = OpenTraceW(ref logFile);
                if (_traceHandle == ulong.MaxValue)
                {
                    StopEtwSession();
                    return;
                }

                _etwActive = true;
                _etwThread = new Thread(ProcessTraceLoop)
                {
                    IsBackground = true,
                    Name = "TaskbarPulse-ETW-FPS"
                };
                _etwThread.Start();
            }
            finally
            {
                Marshal.FreeHGlobal(propsPtr);
            }
        }
        catch
        {
            _etwActive = false;
        }
    }

    private void ProcessTraceLoop()
    {
        try
        {
            ulong[] handles = [_traceHandle];
            _ = ProcessTrace(handles, 1, IntPtr.Zero, IntPtr.Zero);
        }
        catch { }
        finally
        {
            _etwActive = false;
        }
    }

    private void OnEtwEventRecord(IntPtr eventRecordPtr)
    {
        if (!_running || eventRecordPtr == IntPtr.Zero) return;

        var header = Marshal.PtrToStructure<EVENT_HEADER>(eventRecordPtr);
        if (header.ProviderId == DxgiProviderGuid &&
            header.EventDescriptor.Id == DxgiPresentStartEventId)
        {
            uint pid = header.ProcessId;
            if (pid == 0) return;

            var queue = _processFrameTimestamps.GetOrAdd(pid, _ => new ConcurrentQueue<long>());
            queue.Enqueue(header.TimeStamp);

            // 防止后台未采样进程队列无限增长
            while (queue.Count > 2000)
            {
                queue.TryDequeue(out _);
            }
        }
    }

    private void StopExistingSessionByName()
    {
        int propsSize = Marshal.SizeOf<EVENT_TRACE_PROPERTIES>() + (EtwSessionName.Length + 1) * 2;
        IntPtr propsPtr = Marshal.AllocHGlobal(propsSize);
        try
        {
            ZeroMemory(propsPtr, propsSize);
            var props = new EVENT_TRACE_PROPERTIES
            {
                Wnode = new WNODE_HEADER { BufferSize = (uint)propsSize },
                LoggerNameOffset = (uint)Marshal.SizeOf<EVENT_TRACE_PROPERTIES>()
            };
            Marshal.StructureToPtr(props, propsPtr, false);
            _ = ControlTraceW(0, EtwSessionName, propsPtr, 1); // EVENT_TRACE_CONTROL_STOP
        }
        catch { }
        finally
        {
            Marshal.FreeHGlobal(propsPtr);
        }
    }

    private void StopEtwSession()
    {
        _etwActive = false;
        if (_traceHandle != 0 && _traceHandle != ulong.MaxValue)
        {
            _ = CloseTrace(_traceHandle);
            _traceHandle = 0;
        }
        if (_sessionHandle != 0)
        {
            StopExistingSessionByName();
            _sessionHandle = 0;
        }
    }

    public void Dispose()
    {
        _running = false;
        StopEtwSession();
    }

    private static void ZeroMemory(IntPtr ptr, int size)
    {
        for (int i = 0; i < size; i++)
            Marshal.WriteByte(ptr, i, 0);
    }

    #region Win32 & ETW P/Invoke

    private delegate void EventRecordCallback(IntPtr eventRecord);

    [StructLayout(LayoutKind.Sequential)]
    private struct WNODE_HEADER
    {
        public uint BufferSize;
        public uint ProviderId;
        public ulong HistoricalContext;
        public long TimeStamp;
        public Guid Guid;
        public uint ClientContext;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EVENT_TRACE_PROPERTIES
    {
        public WNODE_HEADER Wnode;
        public uint BufferSize;
        public uint MinimumBuffers;
        public uint MaximumBuffers;
        public uint MaximumFileSize;
        public uint LogFileMode;
        public uint FlushTimer;
        public uint EnableFlags;
        public int AgeLimit;
        public uint NumberOfBuffers;
        public uint FreeBuffers;
        public uint EventsLost;
        public uint BuffersWritten;
        public uint LogBuffersLost;
        public uint RealTimeBuffersLost;
        public IntPtr LoggerThreadId;
        public uint LogFileNameOffset;
        public uint LoggerNameOffset;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct EVENT_TRACE_LOGFILEW
    {
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? LogFileName;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? LoggerName;
        public long CurrentTime;
        public uint BuffersRead;
        public uint ProcessTraceMode;
        public EVENT_TRACE CurrentEvent;
        public TRACE_LOGFILE_HEADER LogfileHeader;
        public IntPtr BufferCallback;
        public uint BufferSize;
        public uint Filled;
        public uint EventsLost;
        public EventRecordCallback? EventRecordCallback;
        public uint IsKernelTrace;
        public IntPtr Context;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EVENT_TRACE
    {
        public EVENT_TRACE_HEADER Header;
        public uint InstanceId;
        public uint ParentInstanceId;
        public Guid ParentGuid;
        public IntPtr MofData;
        public uint MofLength;
        public uint ClientContext;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EVENT_TRACE_HEADER
    {
        public ushort Size;
        public ushort FieldTypeFlags;
        public uint Version;
        public uint ThreadId;
        public uint ProcessId;
        public long TimeStamp;
        public Guid Guid;
        public uint KernelTime;
        public uint UserTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TRACE_LOGFILE_HEADER
    {
        public uint BufferSize;
        public uint Version;
        public uint ProviderVersion;
        public uint NumberOfProcessors;
        public long EndTime;
        public uint TimerResolution;
        public uint MaximumFileSize;
        public uint LogFileMode;
        public uint BuffersWritten;
        public Guid LogInstanceGuid;
        public IntPtr LoggerName;
        public IntPtr LogFileName;
        public TIME_ZONE_INFORMATION TimeZone;
        public long BootTime;
        public long PerfFreq;
        public long StartTime;
        public uint ReservedFlags;
        public uint BuffersLost;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct TIME_ZONE_INFORMATION
    {
        public int Bias;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string StandardName;
        public SYSTEMTIME StandardDate;
        public int StandardBias;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DaylightName;
        public SYSTEMTIME DaylightDate;
        public int DaylightBias;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEMTIME
    {
        public ushort Year, Month, DayOfWeek, Day, Hour, Minute, Second, Milliseconds;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EVENT_DESCRIPTOR
    {
        public ushort Id;
        public byte Version;
        public byte Channel;
        public byte Level;
        public byte Opcode;
        public ushort Task;
        public ulong Keyword;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EVENT_HEADER
    {
        public ushort Size;
        public ushort HeaderType;
        public ushort Flags;
        public ushort EventProperty;
        public uint ThreadId;
        public uint ProcessId;
        public long TimeStamp;
        public Guid ProviderId;
        public EVENT_DESCRIPTOR EventDescriptor;
        public ulong ProcessorTime;
        public Guid ActivityId;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern uint StartTraceW(out ulong sessionHandle, string instanceName, IntPtr properties);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ControlTraceW(ulong traceHandle, string instanceName, IntPtr properties, uint controlCode);

    [DllImport("advapi32.dll")]
    private static extern uint EnableTraceEx2(
        ulong traceHandle, ref Guid providerId, uint controlCode, byte level,
        ulong matchAnyKeyword, ulong matchAllKeyword, uint timeout, IntPtr enableParameters);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern ulong OpenTraceW(ref EVENT_TRACE_LOGFILEW logfile);

    [DllImport("advapi32.dll")]
    private static extern uint ProcessTrace(ulong[] handleArray, uint handleCount, IntPtr startTime, IntPtr endTime);

    [DllImport("advapi32.dll")]
    private static extern uint CloseTrace(ulong traceHandle);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("kernel32.dll")]
    private static extern bool QueryPerformanceCounter(out long lpPerformanceCount);

    [DllImport("kernel32.dll")]
    private static extern bool QueryPerformanceFrequency(out long lpFrequency);

    #endregion
}
