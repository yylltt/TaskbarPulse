# TaskbarPulse

Windows 10/11 任务栏与悬浮窗系统性能及游戏帧率监视器（C# .NET 8 + WPF Fluent 风格）。

## 核心功能

- **双显示形态一键切换**：
  - **任务栏吸附模式**：紧贴系统托盘左侧融合显示，自动适配任务栏深/浅色主题；按住 `Alt` 拖动可微调水平位置，全屏游戏/视频自动隐藏。
  - **桌面悬浮窗模式**：半透明圆角 Fluent 卡片，支持自由拖动与边缘吸附、透明度调节、位置锁定，全屏游戏时可保留置顶看帧率。
- **全维度实时监控**：
  - 实时上传 / 下载网速（支持全部物理网卡自动汇总或指定单网卡）
  - CPU 占用率、CPU 温度与主频
  - 内存占用率与物理内存用量
  - GPU 温度与使用率（基于 LibreHardwareMonitorLib，兼容 Intel / AMD / NVIDIA）
  - **无侵入游戏帧率 (FPS)**：双引擎设计，零 DLL 注入，反作弊安全：
    1. 优先读取 **RTSS (RivaTuner / MSI Afterburner)** 共享内存（无需管理员权限）
    2. 原生 **Windows ETW (`Microsoft-Windows-DXGI`)** 统计前台游戏 Present 帧率（PresentMon 原理，需管理员权限）
- **历史流量统计**：
  - 按日持久化记录，支持 **列表视图**（按日 / 周 / 月 / 年汇总）与 **日历热力视图**
  - 支持 **均衡比例**（中位数与峰值自适应）、线性比例、对数比例
- **便捷交互**：
  - 左键双击支持配置为：**清理内存**（释放工作集与 Standby List）、打开任务管理器、打开自定义程序或无操作
  - 开机自启动：支持普通用户注册表启动与管理员计划任务启动（免 UAC 弹窗）

## 本地构建与打包

```powershell
# 运行调试
dotnet run

# 打包为单文件 x64 EXE（依赖本机 .NET 8 Desktop Runtime，体积极小）
dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish
```
