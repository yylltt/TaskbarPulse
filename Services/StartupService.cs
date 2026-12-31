using System.Diagnostics;
using System.Security.Principal;
using Microsoft.Win32;

namespace TaskbarPulse.Services;

/// <summary>
/// 开机自启动管理：支持普通用户注册表启动与管理员计划任务启动
/// </summary>
public static class StartupService
{
    private const string AppName = "TaskbarPulse";
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static bool IsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var principal = new WindowsPrincipal(identity);
        return principal.IsInRole(WindowsBuiltInRole.Administrator);
    }

    public static string GetExecutablePath()
    {
        return Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule?.FileName ?? "";
    }

    /// <summary>
    /// 应用开机自启动配置
    /// </summary>
    public static (bool Success, string Message) Apply(bool enable, bool asAdmin)
    {
        var exePath = GetExecutablePath();
        if (string.IsNullOrWhiteSpace(exePath))
            return (false, "无法获取当前程序路径。");

        // 先清理旧注册表和计划任务，避免重复启动
        RemoveRegistryRun();
        RemoveScheduledTask();

        if (!enable)
            return (true, "已关闭开机自启动。");

        if (asAdmin)
        {
            if (!IsAdministrator())
            {
                return (false, "启用管理员权限开机自启动需要当前程序以管理员身份运行。");
            }
            var created = CreateAdminScheduledTask(exePath);
            return created
                ? (true, "已通过计划任务配置管理员开机自启动。")
                : (false, "创建管理员计划任务失败。");
        }
        else
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
                key?.SetValue(AppName, $"\"{exePath}\"");
                return (true, "已配置当前用户开机自启动。");
            }
            catch (Exception ex)
            {
                return (false, $"写入开机启动项失败：{ex.Message}");
            }
        }
    }

    public static void RestartAsAdministrator()
    {
        var exePath = GetExecutablePath();
        if (string.IsNullOrWhiteSpace(exePath)) return;

        try
        {
            var psi = new ProcessStartInfo(exePath)
            {
                UseShellExecute = true,
                Verb = "runas"
            };
            Process.Start(psi);
            System.Windows.Application.Current?.Shutdown();
        }
        catch
        {
            // 用户取消 UAC 提权
        }
    }

    private static void RemoveRegistryRun()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            key?.DeleteValue(AppName, throwOnMissingValue: false);
        }
        catch { }
    }

    private static bool CreateAdminScheduledTask(string exePath)
    {
        try
        {
            var args = $"/Create /TN \"{AppName}\" /TR \"\\\"{exePath}\\\"\" /SC ONLOGON /RL HIGHEST /F";
            var psi = new ProcessStartInfo("schtasks.exe", args)
            {
                CreateNoWindow = true,
                UseShellExecute = false
            };
            using var proc = Process.Start(psi);
            proc?.WaitForExit(5000);
            return proc?.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    private static void RemoveScheduledTask()
    {
        try
        {
            var psi = new ProcessStartInfo("schtasks.exe", $"/Delete /TN \"{AppName}\" /F")
            {
                CreateNoWindow = true,
                UseShellExecute = false
            };
            using var proc = Process.Start(psi);
            proc?.WaitForExit(3000);
        }
        catch { }
    }
}
