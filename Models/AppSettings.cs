using System.Text.Json.Serialization;

namespace TaskbarPulse.Models;

/// <summary>
/// 显示形态模式
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DisplayMode
{
    /// <summary>嵌入/吸附在 Windows 任务栏右侧</summary>
    Taskbar,
    /// <summary>桌面置顶悬浮小窗</summary>
    Floating
}

/// <summary>
/// 主题模式
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ThemePreference
{
    System,
    Light,
    Dark
}

/// <summary>
/// 双击触发的操作
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DoubleClickAction
{
    CleanMemory,
    OpenTaskManager,
    OpenCustomApp,
    None
}

/// <summary>
/// 应用程序配置模型
/// </summary>
public class AppSettings
{
    // 外观与模式
    public DisplayMode DisplayMode { get; set; } = DisplayMode.Taskbar;
    public ThemePreference Theme { get; set; } = ThemePreference.System;
    public double FloatingOpacity { get; set; } = 0.88;
    public bool LockFloatingPosition { get; set; } = false;
    public double FloatingLeft { get; set; } = -1;
    public double FloatingTop { get; set; } = -1;
    public int TaskbarOffsetX { get; set; } = 8;
    public int SecondaryTaskbarOffsetX { get; set; } = 12;
    public bool HideOnFullscreen { get; set; } = true;
    public bool CompactLayout { get; set; } = false;

    // 采样与监控项开关
    public int RefreshIntervalMs { get; set; } = 1000;
    public bool ShowNetwork { get; set; } = true;
    public bool ShowCpuUsage { get; set; } = true;
    public bool ShowMemoryUsage { get; set; } = true;
    public bool ShowCpuTemp { get; set; } = true;
    public bool ShowCpuFreq { get; set; } = false;
    public bool ShowGpuTemp { get; set; } = true;
    public bool ShowGpuUsage { get; set; } = false;
    public bool ShowFps { get; set; } = true;
    public string SelectedNetworkAdapter { get; set; } = "ALL";

    // 交互与自启
    public DoubleClickAction DoubleClickAction { get; set; } = DoubleClickAction.CleanMemory;
    public string CustomAppPath { get; set; } = "";
    public bool AutoStart { get; set; } = false;
    public bool AutoStartAsAdmin { get; set; } = false;
}
