using System.Diagnostics;
using System.Runtime.InteropServices;

namespace TaskbarPulse.Services;

/// <summary>
/// 内存清理服务：清理进程工作集并在管理员模式下清理系统 Standby List
/// </summary>
public static class MemoryCleanerService
{
    public record CleanResult(long ReleasedBytes, double BeforePercent, double AfterPercent, bool DeepCleaned);

    public static CleanResult CleanMemory()
    {
        var (beforeUsed, beforePercent) = GetMemorySnapshot();

        // 1. 清理可访问的用户进程工作集
        foreach (var proc in Process.GetProcesses())
        {
            try
            {
                if (proc.Id <= 4) continue;
                _ = EmptyWorkingSet(proc.Handle);
            }
            catch
            {
                // 系统受保护进程跳过
            }
            finally
            {
                proc.Dispose();
            }
        }

        // 2. 管理员模式下额外尝试清理系统 Standby List（需要 SeProfileSingleProcessPrivilege）
        bool deepCleaned = false;
        if (StartupService.IsAdministrator())
        {
            if (EnablePrivilege("SeProfileSingleProcessPrivilege"))
            {
                int cmd = 4; // MemoryPurgeStandbyList
                IntPtr ptr = Marshal.AllocHGlobal(sizeof(int));
                try
                {
                    Marshal.WriteInt32(ptr, cmd);
                    int status = NtSetSystemInformation(80, ptr, sizeof(int)); // SystemMemoryListInformation = 80
                    deepCleaned = status == 0;
                }
                finally
                {
                    Marshal.FreeHGlobal(ptr);
                }
            }
        }

        var (afterUsed, afterPercent) = GetMemorySnapshot();
        long released = Math.Max(0, (long)beforeUsed - (long)afterUsed);
        return new CleanResult(released, beforePercent, afterPercent, deepCleaned);
    }

    private static (ulong UsedBytes, double Percent) GetMemorySnapshot()
    {
        var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (GlobalMemoryStatusEx(ref mem) && mem.ullTotalPhys > 0)
        {
            ulong used = mem.ullTotalPhys - mem.ullAvailPhys;
            return (used, (double)used / mem.ullTotalPhys * 100.0);
        }
        return (0, 0);
    }

    private static bool EnablePrivilege(string privilegeName)
    {
        if (!OpenProcessToken(GetCurrentProcess(), 0x0020 | 0x0008, out IntPtr token))
            return false;

        try
        {
            if (!LookupPrivilegeValue(null, privilegeName, out LUID luid))
                return false;

            var tp = new TOKEN_PRIVILEGES
            {
                PrivilegeCount = 1,
                Luid = luid,
                Attributes = 0x00000002 // SE_PRIVILEGE_ENABLED
            };

            return AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero);
        }
        finally
        {
            CloseHandle(token);
        }
    }

    #region Win32 P/Invoke

    [DllImport("psapi.dll", SetLastError = true)]
    private static extern bool EmptyWorkingSet(IntPtr hProcess);

    [DllImport("ntdll.dll")]
    private static extern int NtSetSystemInformation(int systemInformationClass, IntPtr systemInformation, int systemInformationLength);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool LookupPrivilegeValue(string? lpSystemName, string lpName, out LUID lpLuid);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool AdjustTokenPrivileges(
        IntPtr tokenHandle, bool disableAllPrivileges, ref TOKEN_PRIVILEGES newState,
        uint bufferLength, IntPtr previousState, IntPtr returnLength);

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TOKEN_PRIVILEGES
    {
        public uint PrivilegeCount;
        public LUID Luid;
        public uint Attributes;
    }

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
