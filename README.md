# Orbit Server Manager

Orbit 是一款面向 Minecraft Java 版服主的服务器启动与管理工具，计划让用户在一个 Windows 桌面窗口中管理本机、家庭服务器和云主机上的多个实例。

**当前为 v0.1 本地模拟原型。** 可在两个模拟实例之间切换，观察直启、MCDR 分层启停、游戏服重启和异常退出。当前不会下载服务端、启动 Java / Python、读取现有存档或开放远程端口。

## 在 Windows 上运行

需要 .NET 10 SDK。使用系统 SDK 时，在仓库根目录执行 `powershell.exe -File .\eng\Start-Orbit.ps1`。如果 SDK 独立安装在 D 盘，可指定包含 `dotnet\dotnet.exe` 的开发目录。

```powershell
powershell.exe -File .\eng\Start-Orbit.ps1 -DevRoot D:\Codex\OrbitDev
```

首次启动会将桌面端与 Agent 发布到 `artifacts/local/`，以后默认复用。仅生成本地运行包可加 `-BuildOnly`。关闭窗口后 Agent 继续运行。更新运行包前先关闭桌面端，在任务管理器中确认路径后结束该模拟版 `Orbit.Agent.exe`，再加 `-Rebuild` 运行。

试用时选择「Fabric 技术服」，依次点击「仅启动 MCDR」「启动游戏服」「仅停游戏服」。此时 MCDR 应保持运行，游戏服应显示已停止。选择「关闭实例」可关闭两层模拟进程。

## 构建与测试

在配置了 .NET 10 的终端中运行以下命令。独立 SDK 的 PowerShell 环境变量示例见 [开发指南](AGENTS.md)。

```powershell
dotnet restore Orbit.slnx
dotnet build Orbit.slnx --no-restore
dotnet test Orbit.slnx --no-build
```

分开调试时，先在一个终端运行 `dotnet run --project src/Orbit.Agent --no-build`，再在另一个终端运行 `dotnet run --project src/Orbit.Desktop --no-build`。按 Ctrl+C 可停止前台 Agent。同一用户只运行一个 Agent。

## 首版计划

- **创建与导入** · 选择目标节点、游戏版本和核心，在目标机器上下载并配置运行环境。支持原地导入已有服务器，保留原始目录和启动脚本。
- **直启与 MCDReforged（MCDR）** · 同一个核心可以选择直接启动或交给 MCDR 托管。界面分别显示 MCDR 和游戏服状态，支持只重启游戏服，也可以关闭整个实例。
- **控制台与监控** · 查看实时日志、发送命令、跟踪主机和进程资源占用。按服务端能力展示在线玩家、TPS 和 MSPT。
- **维护与恢复** · 编辑配置、管理 MCDR 插件和权限，执行停服备份与恢复。升级前先校验备份。

## 目标架构

Orbit Desktop 负责界面，Orbit Agent 在每台目标机器上执行下载、进程管理和备份。按此设计，关闭桌面窗口或远程连接中断后，服务器仍由所在节点的 Agent 管理。

桌面端优先支持 Windows，Agent 面向 Windows 和 Linux。本机通过命名管道通信，远程管理默认关闭，启用后通过 HTTPS 和 SignalR 通信。

## 开发资料

项目采用 C#、.NET 10 LTS 和 Avalonia UI 12，后台采用 .NET Worker Service 与 ASP.NET Core，节点数据使用 SQLite 和 EF Core。

- [设计方案](DESIGN.md) 说明模块依赖、业务流程、MCDR 适配、里程碑和验收场景。
- [开发指南](AGENTS.md) 约定工程命名、架构边界、数据保护和验证要求。
