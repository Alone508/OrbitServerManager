# Orbit Server Manager 开发指南

适用于整个仓库。开始任务前阅读 [DESIGN.md](DESIGN.md) 的相关章节。默认使用简体中文沟通和撰写项目文档，代码标识符使用英文。当前为 v0.2 本机进程管理阶段。生产 Agent 会执行真实的 Java 和 MCDR 进程，模拟器仅用于回归测试。远程管理尚未接入。仅处理文档任务时不要顺带生成项目或安装依赖。

## 产品与模块命名

- 正式名称 **Orbit Server Manager**，简称 **Orbit**。发布页、安装器和关于页使用全称。建议仓库名 `OrbitServerManager`，解决方案名 `Orbit.slnx`，.NET 根命名空间 `Orbit`。
- .NET 模块采用 `Orbit.<Module>`，目录、项目文件主名和根命名空间一致。使用 PascalCase，保留 `Orbit.MCDR` 的大写。测试使用 `tests/Orbit.Tests` 或 `tests/Orbit.<Module>.Tests`。
- 桌面与通信模块为 `Orbit.Desktop`、`Orbit.Client`、`Orbit.Contracts`。节点服务为 `Orbit.Agent`。显示名分别为 Orbit Desktop 和 Orbit Agent，Windows 发布程序分别为 `Orbit.exe` 和 `Orbit.Agent.exe`。
- 业务与平台模块为 `Orbit.Core`、`Orbit.Application`、`Orbit.Platform`、`Orbit.Infrastructure`、`Orbit.Providers`、`Orbit.Minecraft`、`Orbit.MCDR`。下文架构说明省略 `Orbit.` 前缀。
- 可选 Python 插件 Orbit Bridge 预留 ID `orbit_bridge`，与 .NET 模块 `Orbit.MCDR` 区分。后续组件沿用设计第 1 节的 Orbit CLI（`Orbit.Cli`）、Orbit Web（`Orbit.Web`）、Orbit SDK（`Orbit.Sdk`）和 Orbit Updater（`Orbit.Updater`）。新增或改名时同步更新两份文档。

## 项目与技术基线

Windows 优先的 Minecraft 多实例启动器，统一管理本地与远程节点。直启和 MCDReforged（MCDR）均为 P0，任何涉及实例、启动、控制台、配置、监控或备份的改动都要评估两种模式。

- C#、.NET 10 LTS、Avalonia UI 12、MVVM、CommunityToolkit.Mvvm。
- Agent 使用 .NET Worker Service 和 ASP.NET Core。本机使用受访问控制的命名管道，远程使用 HTTPS REST 和 SignalR。
- SQLite / EF Core 管理节点数据，JSON 保存可迁移清单，Serilog 记录应用日志。使用 xUnit 测试，计划通过 GitHub Actions 验证。
- 首期桌面主测 Windows 11 x64，兼容测试 Windows 10 22H2。Agent 同时面向 Windows 与 Linux。实际支持范围以测试记录为准。

## 架构约束

1. Desktop 经 Client 和 Contracts 调用 Agent。文件、下载、运行时、进程和任务均由目标节点执行。不得用桌面机器的路径、环境变量或 OS 规则推断远程环境。
2. Core 和 Contracts 保持独立。Application 依赖 Core 并定义接口。Platform、Infrastructure、Providers、Minecraft、MCDR 实现接口，由 Agent 组合。禁止业务层反向依赖 UI、数据库实现或具体下载源。完整依赖表见设计第 2 节。
3. 核心、运行方式、节点三个维度分别建模。Minecraft 生成游戏启动计划，监督器负责执行。禁止假定所有核心都能直接通过单个 JAR 启动。
4. 按实例串行化互斥操作，请求去重。区分预期状态、观察状态和连接状态。桌面退出或断线不触发停服。禁止仅凭 PID、单条日志或超时判断可重新启动。
5. 网络、磁盘和进程操作保持异步且支持取消。日志使用有界缓冲、批量更新和虚拟列表。指标缺失显示不可用。配置、数据库和协议变更必须考虑旧版本迁移及回退。

## MCDR 必守事项

- 先读设计第 5 节。Agent 监督 MCDR，MCDR 管理游戏子进程。禁止旁路启动第二个 Java 进程或绕过 MCDR 写入游戏服标准输入。
- 分开记录 MCDR 根目录与游戏工作目录、外层与内层状态、运行代次、日志来源和资源占用。分清 MCDR 插件、Bukkit 插件与 Mod，读取配置中的实际目录。
- 明确区分仅停游戏服、退出 MCDR、完整关闭、内层重启和整体重启。按版本核验命令能力及执行结果。插件和 Agent 不得竞争自动重启。失去控制时先核验进程归属。
- 新实例优先使用独立 venv 和明确的解释器路径。禁止全局升级依赖或在已导入目录重新初始化。保留自定义 handler、脚本、编码、权限、未知配置和插件数据。
- 插件安装、更新、依赖变更和配置写回须提供变更预览与恢复路径。修改 MCDR 集成前核对目标版本的 [配置](https://docs.mcdreforged.com/zh-cn/latest/configuration.html) 和 [命令](https://docs.mcdreforged.com/zh-cn/latest/command/mcdr.html)。

## 数据与安全

- 默认只读识别已有目录。禁止未经用户明确授权执行导入脚本、同意 EULA、删除实例数据、覆盖世界、强杀进程或向公网开放管理端口。
- 远程功能默认关闭。启用后必须认证、授权、加密及审计。控制台、插件安装和启动参数修改属于高权限操作。不要将密码、令牌、私钥或用户真实日志提交到仓库。
- 规范化并验证目标路径，处理符号链接、目录联接、压缩包越界和外部数据目录。升级、切换模式和恢复前先备份并校验。保留用户已有修改。
- 测试使用临时目录、模拟进程和脱敏样本。不要对用户真实世界、在线服务器或现有 Python 环境执行破坏性测试。

## 独立 SDK 环境

本机系统 SDK 为 .NET 9，开发使用独立安装的 .NET 10。在 PowerShell 会话内设置以下变量，不修改全局 PATH。其他机器已有 .NET 10 时可跳过。

```powershell
$env:DOTNET_ROOT = 'D:\Codex\OrbitDev\dotnet'
$env:PATH = "$env:DOTNET_ROOT;$env:PATH"
$env:DOTNET_CLI_HOME = 'D:\Codex\OrbitDev\home'
$env:NUGET_PACKAGES = 'D:\Codex\OrbitDev\packages'
$env:NUGET_HTTP_CACHE_PATH = 'D:\Codex\OrbitDev\http'
```

## v0.2 运行与测试

- 使用 v2 管道、`%LOCALAPPDATA%\Orbit\Local` 和 `artifacts/local-v023/`，不要停止其他版本的 Agent。桌面断开不会结束进程。中断标记未经核验不可清除。
- Windows v0.2.3 的入口和会话进程共用 Orbit.Agent.exe。仅后者（内部参数 `--session-host`）持有 agent.lock、数据库和子进程输入。保持两个管道均限制当前用户。测试异常退出用隔离管道、独立数据目录和测试入口自退，禁止终止生产进程树。性能测试分别记录桌面、入口和会话进程。
- 在本机 PowerShell 设置 `$env:ORBIT_TEST_PYTHON = 'D:\Codex\OrbitDev\mcdr-test\Scripts\python.exe'` 以运行 MCDR 集成测试。其他环境需指向安装了 MCDR 的隔离解释器。JDK 工具需位于 PATH，测试自行编译临时 JAR。未提供测试 Python 时记录跳过项。
- 仅对已确认可信的解释器执行版本探测。禁止在扫描中执行导入的服务端启动命令。修改 MCDR 配置解析时验证原文件保持不变，禁止把原始启动命令或用户控制台输出写入普通日志。
- Windows 发布验证可使用 `powershell.exe -File .\eng\Start-Orbit.ps1 -DevRoot D:\Codex\OrbitDev -BuildOnly`，发布前确认目标目录未被运行中的 v0.2 占用。

## 变更与验证

- 所有 Git 提交说明（包括标题和正文）统一使用英文。
- 保持改动聚焦。行为、依赖边界、配置结构或兼容范围改变时同步更新设计和相关测试。新增框架或改变技术基线时记录理由。
- 仅文档变更检查 UTF-8、相对链接、Markdown 表格与代码围栏、术语及流程一致性。
- 在仓库根目录执行 `dotnet restore Orbit.slnx`、`dotnet build Orbit.slnx --no-restore`、`dotnet test Orbit.slnx --no-build`。测试项目为 `tests/Orbit.Tests`。Windows 本地发布验证使用 `powershell.exe -File .\eng\Start-Orbit.ps1 -BuildOnly`。
- 生命周期改动至少覆盖直启、MCDR 两层启停、重连、重复请求与异常退出。路径改动覆盖 Windows / Linux、中文、空格及非默认目录。完整验收矩阵见设计第 7 节。
- 交付时报告实际变更、已执行验证与未覆盖风险。不得把设计目标、模拟测试或未执行的命令写成已实现或已通过。
