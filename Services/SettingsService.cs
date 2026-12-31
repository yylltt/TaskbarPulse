using System.IO;
using System.Text.Json;
using TaskbarPulse.Models;

namespace TaskbarPulse.Services;

/// <summary>
/// 配置持久化服务（优先程序目录便携存储，无写权限时回退到 LocalAppData）
/// </summary>
public class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public string DataDirectory { get; }
    public string SettingsFilePath { get; }
    public AppSettings Current { get; private set; }

    public event Action<AppSettings>? SettingsChanged;

    public SettingsService()
    {
        DataDirectory = ResolveWritableDataDirectory();
        SettingsFilePath = Path.Combine(DataDirectory, "settings.json");
        Current = Load();
    }

    private static string ResolveWritableDataDirectory()
    {
        var baseDir = AppContext.BaseDirectory;
        try
        {
            var probe = Path.Combine(baseDir, ".write_test");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return baseDir;
        }
        catch
        {
            var fallback = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "TaskbarPulse");
            Directory.CreateDirectory(fallback);
            return fallback;
        }
    }

    public AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsFilePath))
            {
                var json = File.ReadAllText(SettingsFilePath);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (loaded != null)
                {
                    Sanitize(loaded);
                    return loaded;
                }
            }
        }
        catch
        {
            // 损坏时回退默认配置
        }
        return new AppSettings();
    }

    public void Save(AppSettings? updated = null)
    {
        if (updated != null)
        {
            Sanitize(updated);
            Current = updated;
        }

        try
        {
            Directory.CreateDirectory(DataDirectory);
            var json = JsonSerializer.Serialize(Current, JsonOptions);
            var tempFile = SettingsFilePath + ".tmp";
            File.WriteAllText(tempFile, json);
            File.Move(tempFile, SettingsFilePath, overwrite: true);
        }
        catch
        {
            // 忽略偶发 IO 错误
        }

        SettingsChanged?.Invoke(Current);
    }

    private static void Sanitize(AppSettings s)
    {
        s.RefreshIntervalMs = Math.Clamp(s.RefreshIntervalMs, 500, 10000);
        s.FloatingOpacity = Math.Clamp(s.FloatingOpacity, 0.35, 1.0);
        s.TaskbarOffsetX = Math.Clamp(s.TaskbarOffsetX, -200, 2000);
        s.SecondaryTaskbarOffsetX = Math.Clamp(s.SecondaryTaskbarOffsetX, -200, 2000);
    }
}
