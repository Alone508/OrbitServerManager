# Orbit Server Manager 设计方案

本文是开发基线，描述计划能力。当前已实现 v0.3 本机创建、下载与进程管理，后续能力、平台、性能和兼容范围仍需实测。开发约定见 [AGENTS.md](AGENTS.md)。

## 1. 产品范围与决策

### 产品与组件命名

正式产品名为 **Orbit Server Manager**，简称 **Orbit**。发布页、安装器和关于页使用全称，日常界面和文档后文使用 Orbit。仓库建议命名为 `OrbitServerManager`，解决方案使用 `Orbit.slnx`，.NET 根命名空间为 `Orbit`。

| 组件显示名 | 工程或发布标识 | 用途 |
|---|---|---|
| Orbit Desktop | `Orbit.Desktop`，Windows 主程序 `Orbit.exe` | 桌面启动与管理界面 |
| Orbit Agent | `Orbit.Agent`，Windows 节点程序 `Orbit.Agent.exe` | 本地与远程节点服务 |
| Orbit Bridge | MCDR 插件 ID 预留 `orbit_bridge` | 可选的 Python 桥接插件，与 .NET 适配模块 `Orbit.MCDR` 分开维护 |
| Orbit CLI | `Orbit.Cli` | 预留命令行管理工具 |
| Orbit Web | `Orbit.Web` | 预留 Web 管理端 |
| Orbit SDK | `Orbit.Sdk` | 预留扩展开发工具包 |
| Orbit Updater | `Orbit.Updater` | 预留更新组件 |

预留名称仅用于保持后续命名一致，不代表已发布或纳入首版。下文用 Desktop 和 Agent 指代对应组件。

### 产品定位

面向个人玩家和多服管理员，在一个 Windows 桌面端管理本机、家庭服务器和云主机上的 Minecraft 服务端。借鉴 PCL2 的创建向导和 Prism 的实例隔离。首次开服只需选节点、版本和核心，进阶用户可检查完整启动计划、保留脚本并接管现有目录。

**MCDReforged（MCDR）是首版核心能力。** 创建向导提供「直接运行」和「通过 MCDR 运行」。核心选择与运行方式相互独立，例如 Fabric + MCDR、Paper + MCDR。两种模式共享下载、监控、备份、自动化与远程操作。直启实例无需 Python。首期聚焦 Java 版，预留原生程序和容器启动能力。

### 技术栈

| 层次 | 基线 | 取舍与边界 |
|---|---|---|
| 语言与运行时 | C#、.NET 10 LTS | Desktop 和 Agent 共用契约与业务类型。采用受维护补丁，LTS 到期前安排升级 |
| 桌面 | Avalonia UI 12、MVVM、CommunityToolkit.Mvvm | Windows 优先，保留跨平台 UI 能力。系统托盘、通知等按平台封装 |
| 监控图表 | 首选 LiveCharts2，备选 ScottPlot | 原型验证 Avalonia 12 兼容、长时间滚动、内存与高 DPI 后定库 |
| 后台 | .NET Worker Service、ASP.NET Core | 本地按用户启动，远程常驻，支持 Windows Service / systemd |
| 通信 | Windows Named Pipe、HTTPS REST、SignalR（优先 WebSocket） | 本地不必开 TCP 端口。REST 处理操作与文件，SignalR 推送事件、指标和日志 |
| 数据 | SQLite、EF Core、JSON、Serilog | 每节点独立数据库，实例清单可迁移。应用日志与原始服务端日志分离 |
| 安装 | HttpClient、独立源适配器、Java、可选 Python venv + pip | 在目标节点解析版本、下载、校验和安装。由 MCDR 官方 CLI 初始化环境 |
| 质量与交付 | xUnit、GitHub Actions、自包含安装版及便携版 | Windows x64 桌面包和按 OS/架构拆分的 Agent 包。Java、Python 另行检测或安装 |

选择 Avalonia 以保留跨平台桌面能力，C# 便于共享进程、网络与异步任务逻辑。代价是需要验证图表、终端渲染、输入法和系统集成。首版采用模块化单体 Agent，避免为每个模块部署独立服务。

### 平台与版本

| 环境 | 首期目标 | 后续 |
|---|---|---|
| Desktop | Windows 11 x64 主测，Windows 10 22H2 x64 兼容测试 | Windows ARM64、Linux、macOS |
| Agent | 同上，另测 Windows Server 2022/2025、Ubuntu 和 Debian x64 | Linux ARM64、其他发行版 |
| 服务端 | Vanilla、Paper、自定义 JAR、Fabric，含 MCDR 组合 | Forge、NeoForge、Purpur、Velocity，再评估 Quilt、Spigot、BungeeCord、基岩版与 Geyser 集成 |
| MCDR | 以官方 2.16.3 稳定文档为设计参照，选定并锁定实测版本 | 其他版本先探测 CLI、配置和命令能力，再开放相应操作 |

Windows 7/8 不在计划内。兼容测试覆盖中文与空格路径、长路径、UTF-8、旧服 GBK、不同换行符和大小写规则。节点按自身 OS 处理路径，跨节点迁移重新解析路径和运行时。

## 2. 架构与模块依赖

### 运行关系

```mermaid
flowchart TD
    UI[Orbit Desktop] -->|本地命名管道| Local[本机 Orbit Agent]
    UI -->|HTTPS / SignalR| Remote[远程 Orbit Agent]
    Local --> Engine[各节点独立运行同一套业务逻辑]
    Remote --> Engine
    Engine --> Tasks[下载 / 配置 / 备份 / 调度]
    Engine --> Direct[直启监督器]
    Engine --> Wrapper[MCDR 监督器]
    Direct --> GameA[游戏服 A]
    Wrapper --> Python[MCDR 进程]
    Python --> GameB[游戏服 B]
```

每台机器的 Agent 持有本机实例的真实状态、文件和进程。Desktop 只消费接口及事件，关闭窗口、退出桌面或网络中断均不触发停服。本机首次使用自动拉起用户级 Agent，需要无人值守时再部署系统服务。两种部署不得同时管理同一实例。

### 源码依赖方向

模块统一使用 `Orbit.<Module>`，模块名采用 PascalCase，`MCDR` 保持全大写。独立 .NET 项目的目录名、项目文件主名和根命名空间一致，例如 `src/Orbit.MCDR/Orbit.MCDR.csproj`。测试项目放在 `tests/`，综合测试用 `Orbit.Tests`，按模块拆分时用 `Orbit.<Module>.Tests`。初期可合并程序集，保留逻辑边界。下表列出允许的直接依赖。

| 模块 | 可直接依赖 | 职责 |
|---|---|---|
| `Orbit.Core` | 无 | 节点、实例、运行方式、状态、启动计划、领域规则 |
| `Orbit.Contracts` | 无 | 版本化请求、响应、事件、错误码、能力声明，无 ORM 或 UI 类型 |
| `Orbit.Application` | `Orbit.Core` | 用例、锁、任务编排，定义存储、监督器、安装器、指标及平台接口 |
| `Orbit.Platform` | `Orbit.Core`、`Orbit.Application` | Windows/Linux 进程树、管道、文件权限、系统指标、凭据存储 |
| `Orbit.Infrastructure` | `Orbit.Core`、`Orbit.Application` | SQLite、迁移、下载队列、缓存、备份、审计和日志持久化 |
| `Orbit.Providers` | `Orbit.Core`、`Orbit.Application` | 将上游版本、构建号、依赖、校验信息归一化，返回安装清单 |
| `Orbit.Minecraft` | `Orbit.Core`、`Orbit.Application` | 核心安装、Java 规则、游戏启动计划、直启、就绪检测、游戏配置 |
| `Orbit.MCDR` | `Orbit.Core`、`Orbit.Application` | Python 环境、MCDR 配置、命令、插件、状态解析，消费通用游戏启动计划 |
| `Orbit.Agent` | `Orbit.Contracts`、`Orbit.Application`、`Orbit.Core` 及全部后端实现 | 组合根，通过依赖注入装配实现，协议映射、授权、任务执行和事件分发 |
| `Orbit.Client` | `Orbit.Contracts` | 封装本地和远程传输、配对、重连、快照及事件订阅 |
| `Orbit.Desktop` | `Orbit.Client`、`Orbit.Contracts` | 页面、视图模型、交互和展示缓存 |
| `Orbit.Tests` | 被测模块 | 单元、契约、集成、端到端及跨平台兼容性测试 |

Application 通过接口调用实现，不反向引用适配器。Minecraft 产出包含可执行文件、参数数组、工作目录、环境和停止策略的启动计划。Application 按实例模式交给直启或 MCDR 实现。MCDR 无需引用具体核心或下载源。新增核心应只补充相应元数据、安装策略、兼容规则和测试。

## 3. 数据所有权与目录

| 对象 | 关键内容 | 持有者 |
|---|---|---|
| Node | 稳定 ID、名称、平台、协议范围、能力、连接状态 | Desktop 保存连接信息，Agent 声明能力 |
| Instance | ID、节点、名称、标签、目录、核心、版本、运行方式、运行时引用、策略 | Agent，实例清单带 schemaVersion |
| Runtime | Java / Python 发行版、版本、架构、路径、来源及检查结果 | 节点本地，跨节点只迁移版本需求 |
| Run | 运行 ID、预期状态、监督器与游戏进程身份、退出原因、时间 | Agent，MCDR 内重启另记游戏运行代次 |
| Operation | 请求 ID、作用域、阶段、进度、错误、可否取消 | Agent，断线可按 ID 查询 |
| Backup | 备份 ID、范围、相对路径、版本、校验值、创建时间 | 目标节点备份索引和归档清单 |

安装版分开程序与可写用户数据，便携版默认使用程序旁的数据目录。已有实例可原地注册，默认先只读扫描，未经同意不在原目录添加清单。以下为新建实例的建议布局。

```text
Data/
  launcher.db                 桌面连接与展示缓存
  settings.json               桌面偏好
  agent.db                    节点索引、任务、审计与指标摘要
Instances/
  Direct/
    instance.json
    server.jar
    world/
  Survival/
    instance.json
    config.yml                MCDR 根目录
    permission.yml
    plugins/                  MCDR 插件
    config/                   MCDR 插件配置
    server/                   由 working_directory 决定
      server.properties
      world/
      plugins/                Bukkit 系插件，按核心存在
      mods/                   Mod，按核心存在
Runtimes/                     共享 Java、Python 基础环境、分实例 venv
Cache/                        可重建的下载缓存
Backups/                      与实例工作目录分离
Logs/                         启动器与 Agent 日志
```

实例清单记录启动器管理的可迁移设置，数据库索引可从清单重建。外部目录注册映射另行导出。现有服务端配置以磁盘文件为准，编辑时检查原文件版本，展示差异并备份后原子替换。未知字段、注释和格式尽量保留，无法保真时只提供原文编辑。密钥不进清单、导出包、普通日志或版本库。

## 4. 核心业务流程

### 创建、安装与导入

1. 选择节点并获取权限、可用空间、系统架构、已安装运行时及功能清单。
2. 选择游戏版本、核心、构建号、运行方式。解析依赖，推荐 Java，若启用 MCDR 则额外选择 Python、MCDR 版本与 handler。
3. 输入目录、端口、内存和 JVM 参数，展示来源、下载量、执行计划、已有文件冲突及协议。由用户明确接受适用的 Minecraft EULA 后再处理相关安装与启动。
4. Agent 在目标机暂存下载，校验上游提供的摘要，执行核心安装器。没有校验信息时标示来源与风险。支持重试、限速、缓存、离线导入及上游允许时的断点续传。
5. 生成游戏启动计划。直启保存参数，MCDR 按第 5 节初始化。验证通过后提交清单与索引，实例进入已停止状态。失败保留诊断，仅清理本次任务创建的暂存内容。
6. 导入已有服时先扫描目录、配置、脚本和运行状态，显示识别依据及不确定项。用户确认后原地注册或复制。不得执行扫描到的脚本，不自动接管无法验证归属的进程。

Java 初筛参考为 1.16.5 及以前常见 Java 8、1.17 常见 16、1.18 至 1.20.4 常见 17、1.20.5 至 1.21.11 常见 21、26.1 起先查 25。最终采用核心、加载器、构建和模组要求的交集，冲突时说明原因。支持扫描、自定义路径、Temurin 下载及多版本共存。兼容规则独立版本化，保存来源与最后有效副本。

### 启动、停止与恢复

1. Desktop 提交节点、实例、操作及唯一请求 ID。Agent 授权、去重并获取实例互斥锁，检查目录占用、进程身份、端口、内存、磁盘、运行时与 EULA。
2. 按启动类型解析 JAR、参数文件、现有脚本或自定义程序。Forge / NeoForge 须保留安装器生成的参数文件与平台脚本。脚本与自定义命令必须由用户明确授权。
3. 监督器启动并收集输出，进程创建成功只表示启动中。根据可靠的就绪信号或协议探测进入运行中，超时显示待确认并保留日志，不重复拉起。
4. 停服先写入预期状态以抑制自动重启，再向正确的控制端发出正常停止指令。超时提示风险并等待明确强停操作。仅结束已核实归属的进程树。
5. 异常退出记录退出码、近期日志及运行代次。按策略退避重试，默认连续失败 3 次暂停并通知。手动停止、维护、升级、恢复和状态未知期间禁止自动拉起。
6. Agent 重启后结合 PID、创建时间、工作目录及可用的控制通道核验。无法恢复标准输入时显示「运行中，控制受限」，不承诺重新附着旧管道，也不另起一个进程。

### 远程连接与实时事件

首次配对核验节点身份，协商协议版本与能力，获取实例快照和事件游标。订阅按节点、实例、运行代次及序号定位。断线显示最后更新时间，重连先对账任务，再补发缺失事件。缓存过期则重新取快照并标记日志缺口。避免重放命令和重复下载。协议不兼容时禁用写操作并给出升级提示。

本地管道按 OS 用户限制访问。远程默认关闭，显式启用后使用 TLS、可撤销设备凭据、最小权限和审计。文件范围限制在授权根内，检查符号链接、目录联接和压缩包路径。原始控制台、上传可执行内容、修改启动命令及安装插件均属于高权限操作。SSH/SFTP 后续用于已有 Linux 机器接入。Minecraft 管理协议、RCON 仅提供对应能力，不公开暴露 RCON，不假设可借此启动已停止的主机进程。

## 5. MCDReforged 专项设计（P0）

### 新建、导入和切换

1. 在目标节点探测 Python、pip、venv 和 MCDR 版本，读取目标包的 Python 版本要求并考虑插件依赖。新建默认每实例独立 venv，记录解释器绝对路径、依赖版本与来源。禁止全局升级 Python 包。已有环境可绑定，变更前展示影响范围。
2. 仅在新建的空根目录用所选解释器执行 `python -m mcdreforged init`，以该版本生成的模板为基础。MCDR 的当前目录为根目录，游戏文件放入解析后的 `working_directory`，默认 `server/`。两者各自的日志与插件目录分开展示。
3. 由启动计划生成 `start_command`。支持时优先使用 exec 参数列表，包含节点上的 Java 绝对路径与分离参数。保留用户已有的 shell 字符串和脚本，禁止静默重写。列表模式和 `start --no-server-start` 从 2.13.0 引入，仍需按实际版本探测。无法可靠解析的自定义命令只提供原文编辑，禁用自动 JVM 参数写回。
4. 匹配 `handler`，Vanilla / Fabric 优先尝试 `vanilla_handler`，Paper 用 `bukkit_handler`，Forge 用 `forge_handler`。允许保留自定义处理器，对未知组合提示验证。分别检查 Agent ↔ Python 与 MCDR ↔ 游戏服的编码，后者由 `encoding`、`decoding` 控制。
5. 导入时联合识别 `config.yml`、`permission.yml`、启动脚本、插件路径和游戏目录，允许指定非默认配置路径。解析相对路径后检查越界和目录重复注册。已有 MCDR 根目录不重复初始化，不移动世界，不覆盖自定义配置。只选中内层游戏目录时提示检查上层 MCDR。
6. 直启切换到 MCDR 或反向切换必须先完整停机、备份、预览目录与命令差异、验证新计划再提交。默认保留原环境和插件数据，失败还原原绑定。切回直启时说明哪些插件能力会停用。

### 双层生命周期

Agent 只启动并监督 MCDR，MCDR 独占游戏服的启动与输入通道。记录外层状态（未运行、启动中、就绪、退出中、异常、未知）和内层状态（未运行、启动中、运行中、停止中、异常、未知）。节点连接状态单独记录。实例卡片同时显示两层，例如「MCDR 运行中 · 游戏服已停止」。

| 用户操作 | 前置状态 | 控制动作 | 成功依据 |
|---|---|---|---|
| 启动整个实例 | 两层均停止 | 在根目录运行 `python -m mcdreforged start` | MCDR 就绪且游戏服就绪 |
| 仅启动 MCDR | 两层均停止且支持该参数 | 启动时加 `--no-server-start` | MCDR 可响应，游戏服未启动 |
| 启动游戏服 | 外层就绪、内层已停 | `!!MCDR server start` | 新一代游戏服就绪 |
| 仅停止游戏服 | 两层均运行 | `!!MCDR server stop` | 游戏服退出，MCDR 仍响应 |
| 重启游戏服 | 两层均运行 | `!!MCDR server restart` | 外层保持，旧游戏进程退出，新一代就绪 |
| 关闭整个实例 | 两层均运行 | `!!MCDR server stop_exit` | 两层均退出 |
| 关闭剩余 MCDR | 仅外层运行 | `!!MCDR server exit` | 外层退出 |
| 重启整个实例 | 可控且无维护任务 | 完整关闭后重新启动 | 新外层与内层均就绪 |

命令以稳定版文档为参照。仅在当前版本和控制通道支持时启用。命令已写入不能视为成功，结合 `!!MCDR status`、进程树、日志、可选协议或桥接事件确认。PID 可能对应 shell，不能直接当作 Java PID。禁止将玩家聊天中的伪造状态文本用作管理指令或唯一判据。

若 MCDR 意外退出而 Java 仍在，标记控制受限，阻止重复启动。若插件自行重启内层，更新代次并取消待执行的重复重启。自动重启只允许一个责任方，导入时默认关闭 Agent 自动重启，确认现有插件策略后再启用。MCDR 仍在而内层退出时先区分主动停服、插件操作和崩溃，证据不足时提示用户。

### 控制台、配置和插件

- **输入与日志**。全部命令经 MCDR 标准输入发送，保留普通游戏命令与 `!!` 前缀。提供 MCDR、游戏服、插件和未识别输出过滤，保留原始行。检测 `disable_console_thread` 和高级控制台与管道的兼容性，输入不可用时禁用控制并说明修复方式。
- **配置与权限**。分别编辑 MCDR 配置、`permission.yml`、插件配置和游戏服配置。区分启动器节点授权、MCDR 玩家权限和 Minecraft OP。修改后按版本选择 `!!MCDR reload config`、`!!MCDR reload permission` 或提示重启，验证结果。禁止将桌面账户自动映射为玩家 owner。
- **专属插件页**。读取全部 `plugin_directories`，分别展示磁盘文件、插件 ID、版本、依赖、启用和实际加载状态。结合 `!!MCDR plugin list` 与 `info` 核对。加载、启用使用文件名，重载、卸载、禁用使用插件 ID。操作后刷新并报告依赖或加载错误。
- **插件安装器 PIM**。优先使用官方插件仓库与 PIM。预览依赖、Python 包和目标目录，支持时先执行 `!!MCDR plugin install <specifier> --dry-run`。确认后安装锁定版本，保留升级前的文件、配置与依赖记录。离线导入先核对来源及兼容性。失败时列出已改变内容，必要时重建隔离环境。禁止默认批量无确认升级。
- **可选增强**。后续可用独立 MCDR 桥接插件提供结构化状态、玩家事件及插件清单，声明接口版本，断开时退回基础能力。基础启停不依赖该插件。

## 6. 界面与功能清单

主导航为首页、实例、下载、节点、任务、备份、设置和关于。实例详情按能力显示概览、控制台、监控、玩家、文件、配置、MCDR、Mod、插件、世界、备份、任务和高级选项。采用简洁的 Fluent 风格，支持明暗主题、跟随系统、可调布局、多语言、高 DPI、托盘和低性能模式，后续增加主题色与背景。

| 区域 | 业务行为 |
|---|---|
| 首页与实例 | 按节点分组显示在线人数、资源预算和最近使用。支持标签、图标、克隆、模板、快捷方式、批量操作、导出及迁移。克隆生成新 ID，重新检查端口 |
| 下载中心 | 核心、Java、MCDR、插件、Mod 分队列展示。默认稳定构建，保留版本锁定、历史记录、可配置镜像和更新前差异。Paper 请求带合规的产品标识与联系方式 |
| 监控 | 主机 CPU、内存、磁盘、网络与运行时间，进程 CPU、物理内存、线程和运行时间，MCDR 与游戏进程分列。TPS、MSPT、玩家、区块、实体、GC 按协议、插件、Mod 或 JVM 实际可用性显示，注明来源和采样时间，缺失不填零 |
| 控制台 | 虚拟列表、分批刷新、ANSI 与 Minecraft 颜色、搜索、正则、等级过滤、暂停滚动、导出、历史、收藏、补全、多标签、弹出窗口、告警与崩溃诊断。系统终端单独授权 |
| 玩家与配置 | 在线列表、白名单、OP、封禁与操作审计。图形和原文双模式编辑 server.properties、核心配置、MOTD、端口、游戏模式、视距等，提醒重启生效项 |
| 文件与世界 | 在授权范围内浏览、上传下载、搜索、文本编辑、压缩解压、导入导出世界。区分移除注册与删除数据，后者单独确认 |
| 资源管理 | Modrinth、CurseForge、Hangar、本地 JAR 与服务端整合包按平台授权接入。检查核心、加载器、依赖、重复项和客户端专用 Mod。MCDR 插件走独立流程 |
| 自动化 | 定时公告、备份、重启、空服停机、资源告警和失败通知。按节点时区记录触发时间、错过任务策略及执行结果。后续支持群组服依赖顺序、可视化编排和扩展接口 |

### 备份、更新与跨节点迁移

首版本地和远程均执行停机完整备份。取得维护锁，暂停调度和自动重启，记录原运行状态，正常关闭全部可写进程。归档世界、核心、配置、插件、模组和实例清单。MCDR 还需覆盖根配置、权限、插件数据、依赖记录及实际游戏目录。外部路径逐项列明并授权，未包含项要明确告知。归档校验后再执行更新，失败保留旧版本和诊断。

恢复先校验版本、空间和归档完整性，备份当前数据，解压到暂存目录，验证后切换。迁移时目标节点重建运行时和 venv，重新绑定路径、端口与凭据，验证启动并确认切换后再决定源实例去留。避免两端同时写同一世界。后续增加按数量、时间、容量清理，增量、异地和经过一致性验证的在线备份。

典型定时重启流程为公告 → 等待 → 保存世界 → 完整停机 → 备份并校验 → 启动 → 检查就绪 → 通知。任一步失败均记录阶段并阻止不安全的后续步骤。

## 7. 里程碑与验收

P0 覆盖首个完整可用版本，按下列里程碑逐步交付。MCDR 从架构和本地原型开始参与验收。

| 阶段 | 交付及通过条件 |
|---|---|
| v0.1 | UI 外壳、Contracts、用户级 Agent、存储、模拟进程。验证直启与 MCDR 双层状态、事件订阅及依赖方向 |
| v0.2 | 原地导入直启与 MCDR 实例，Java / Python 探测、控制台和分层启停。关闭桌面再连不影响游戏 |
| v0.3 | Vanilla、Paper、Fabric、自定义 JAR、Java 下载，MCDR 隔离安装、初始化、配置与插件管理。新建服能从空目录进入可玩状态 |
| v0.4 | 分层监控、文件、玩家、配置、备份恢复。验证恢复后世界、MCDR 权限、插件与配置可用 |
| v0.5 | Windows / Linux 远程 Agent，配对、远程下载、管理、重连、故障恢复。在远程节点重复直启与 MCDR 主流程 |
| v0.6–0.9 | 扩展核心、Mod 和插件生态、任务调度、群组服、诊断、迁移、更新与可选桥接 |
| v1.0 | 兼容矩阵、长稳与负载测试、权限审计、迁移演练、安装版和便携版、使用文档 |

### v0.1 实现边界

- 当前用户的 Agent 通过本地命名管道提供版本 1 的请求与快照订阅，暂不监听网络端口。桌面断线后自动重连，重新订阅取得最新完整快照。慢订阅者合并中间状态，最近活动仅供展示，不作为审计日志。
- 两个固定模拟实例使用同步状态转换。直启和 MCDR 监督器分别验证操作，游戏启动或重启递增代次。模拟崩溃仅改变内层状态。单节点串行写入，最近 1024 个操作请求按 ID 在进程内去重。真实进程探测、持久化去重和分实例并行调度留待后续阶段。
- Windows 原型仅在 `%LOCALAPPDATA%\Orbit\Simulation` 写入用户级锁、Serilog 日志和独立的 `simulation-v1.db`。SQLite 保存模拟快照，重启恢复模拟状态。正式实例库将独立迁移，不能将模拟记录当作真实进程。下载源项目仅保留模块边界。
- 本地运行包中的 Desktop 在首次连接超时后尝试启动同目录下的 `Agent/Orbit.Agent.exe`。源码调试可分别启动两端，详见 [README](README.md)。

### v0.3 本机安装与管理

- Desktop 通过 Client 和 v2 管道请求 Plan，Agent 组合 InstallService、OfficialDownloads 和 McdrTools。预览票据仅驻留内存，最多保留 8 份。Create 按请求 ID 去重，确认时消费票据，支持 Progress 和 Cancel，任务超时 30 分钟。
- Vanilla 使用 Mojang 元数据和 SHA-1，Paper 使用 Fill v3 和 SHA-256，Fabric 使用 Meta v2 启动器（无上游摘要），后两者预取原版服务端。Temurin 使用 Adoptium Windows x64 JRE ZIP 和 SHA-256。自定义 JAR 在预览和复制时校验。支持已校验文件缓存和下载重试，尚无限速、断点续传或离线版本目录。
- 新目录在同级暂存，生成 orbit.json、启动参数、本机端口与已确认的协议文件，移动到目标后注册 SQLite。文件提交和数据库写入不是同一事务，若注册失败应核对已落盘目录并手动导入。不会自动启动。仅下载 Java 不注册实例。
- MCDR 通过独立 venv 初始化空目录，使用 exec 列表与 UTF-8。写回通过 PreviewEdit 和 ApplyEdit，按实例互斥，核对原文件摘要，单文件备份到节点 backups，校验失败时回滚。不能通过编辑切换游戏目录。运行时控制仍经 MCDR 标准输入。
- Windows 隔离实测覆盖 1.21.1 Vanilla、Fabric Loader 0.20.1、Paper 133、Temurin 21、Python 3.11 和 MCDR 2.15.7。验证真实启停与存档、Paper 中文回显、配置恢复、本地样例插件加载和开关、官方 PIM 下载预览。未验证联网玩家加入、第三方插件实际执行、Linux 安装和长时负载。

### v0.2 实现边界

- 生产 Agent 使用 v2 管道，注册信息与未确认退出标记保存在 Windows 用户目录 `%LOCALAPPDATA%\Orbit\Local\agent.db`。模拟库不迁移，模拟适配器仅用于测试。会话监管进程重启后对未确认退出的实例保守锁定，入口恢复见 v0.2.3。
- 原地导入采用扫描、预览、单次确认和启动前复查。扫描只读取目标目录，并在独立工作目录探测解释器。拒绝越界、链接、重复嵌套和未经确认的配置漂移。端口检查不能证明没有外部进程，仍需用户确认。直启支持单个可执行 JAR 和 UTF-8 / GBK。自动发现采用环境变量和 PATH，尚不下载运行时。
- MCDR 由 Python 模块启动。使用 YamlDotNet 解析 YAML 标量和列表，保留 shell / exec 命令。使用临时配置副本兼容重定向管道，正常退出后清除。原有权限文件仍交给 MCDR 使用。支持中英文常见日志，依靠服务端标准 Done 输出判断就绪，自定义 handler 可能需要进一步适配。操作超过 60 秒未确认时提示核验，不自动强杀、重启或接管。
- 会话按实例串行控制，操作 ID 在 Agent 进程内去重。状态订阅和日志游标分开。控制台每 250 毫秒按需读取，每批最多 40 行，Agent 每实例保留最近 1000 行，每行最多 4096 字符。队列覆盖时显示缺口。原始控制台仅对本机用户开放。
- v0.2.1 的 Windows 端口预检增加临时独占绑定探测，补充监听列表无法发现的端口冲突。探测完成后立即释放，无法排除之后的竞争。未收到就绪标记且未请求正常关闭的进程提前退出，即使退出码为 0 也按失败处理。识别 Paper 时间戳与级别合并的控制台格式，以及 MCDR 包裹的输出。

### v0.2.2 界面、日志与恢复

- 控制台支持关键词、警告与错误、MCDR 和 Orbit 筛选。按批更新虚拟列表。清屏不删除文件或 Agent 缓存。Agent 每实例和桌面当前视图分别限制为 1000 行、524288 个 UTF-16 代码单元，任一达到上限即淘汰较早输出。Agent 自身的 Serilog 文件按日或约 4 MiB 滚动，保留最近 7 个文件。
- 有进程时按 250 毫秒读取，满批后约 15 毫秒追赶。停服后读完尾部即暂停，状态、选择、返回控制台或重连触发读取。v2 快照和日志响应新增可选 AgentId，标识本次 Agent 进程。更换后台时丢弃旧游标和导入确认，旧版未提供标识时重连后重新读取。
- 生命周期命令写入未确认时取消待执行重启，状态转为待核验，不自动重发。超时也取消待执行的外层重启。成功连接后再次意外断线可重新尝试拉起本机 Agent，仍不接管归属未知的游戏进程。
- Windows Release 隔离副本，20 个逻辑处理器，3 个无活动进程的实例（含 1 个待核验），1120 × 800 窗口，启动 10 秒后观察 20 秒。末次工作集采样中，v0.2.1 桌面约 195 MiB，v0.2.2 默认渲染约 217 MiB，软件渲染并关闭 GPU 合成约 163–169 MiB，Agent 约 69–71 MiB。单轮短测存在波动，桌面未达到初始目标。保留默认渲染，Windows 可用 `--software-rendering` 选择软件模式。未评估长期滚动帧率。

### v0.2.3 稳定性与性能

- Windows 使用同一 Agent 可执行文件的两个进程。入口持有 `gateway.lock`，代理当前用户的 v2 管道。会话进程持有 `agent.lock`、SQLite、请求去重表、日志和 Java 或 MCDR 的标准输入。内部管道也限当前用户，未新增网络监听。非 Windows 仍使用单进程。
- 入口退出时会话进程继续监管活动实例。桌面重新拉起入口后，通过原会话进程恢复状态和控制，AgentId 保持不变，未确认的写入不重发。若入口已退出且无在途写入、活动进程和退出清理任务，会话进程按 5 秒周期检测并退出。会话进程本身崩溃时只恢复注册信息，原控制管道不可重建，未确认退出的实例继续锁定。
- 并发状态发布按修订号串行入队，防止慢订阅者丢失最新快照。实例控制仍使用各自的互斥锁。MCDR 内层异常退出期间阻止直接启动，外层在启动或运行阶段消失且未确认内层退出时保留中断标记。普通控制台命令返回确认或错误，状态通过订阅获取。
- Windows 默认使用软件渲染，可用 `--platform-rendering` 恢复平台选择。最小化暂停日志读取，恢复后按游标补读。其他实例状态变化不再唤醒当前静止的控制台。
- 本机 Windows Release 对照测试使用 20 个逻辑处理器、1120 × 800 双窗口和三个隔离实例。每个窗口按 200 毫秒间隔注入 40 行模拟输出，共 1200 批。每 10 秒采样一次，共 29 次。软件与平台渲染初始工作集分别约 168 和 197 MiB，末次约 189 和 223 MiB，进程累计 CPU 时间约 3.5 和 1.5 秒。桌面空闲工作集仍高于初始目标。
- 另测两组四实例恢复，每组含两个直启 Java 测试 JAR 和两个由 MCDR 2.15.7 管理的测试 JAR。入口自退后分别手动重建入口和由桌面自动拉起。核对会话标识、受管 PID、逐实例命令回显和正常停服。持续输出组恢复后末次采样桌面约 193 MiB、入口约 37 MiB、会话进程约 97 MiB。上述为分钟级测试，未覆盖长期生产负载或真实世界存档。

### v0.2 最终验收（提前结束）

2026-12-29，Windows 11 x64、i9-12900H、Java 21.0.3、MCDR 2.15.7。以 0.2.3 加 Java 探测修复构建 Release 隔离副本，使用独立管道和数据库，加入仅用于验收的入口自退和关窗触发器。两台官方 Vanilla 1.21.1 使用独立超平坦世界、回环监听和白名单，分别直启与 MCDR 托管（vanilla_handler、exec、中文及空格目录），各限制 1 GiB Java 堆，无玩家。

- 22:45:19 两服就绪，23:32:47 请求关闭。并发约 47 分 28 秒。每分钟一轮，共完成 47 轮状态、进程身份、独立命令回显与玩家列表检查。每十分钟检查存档与 MCDR 状态，共 5 轮。入口自退一次，约 2.97 秒后重新取得原会话，两个 Java 和 MCDR 进程均未更换。
- 末次工作集约为桌面 152 MiB、入口 48 MiB、会话进程 99 MiB、两个 Java 分别 470 和 458 MiB。重建后的入口句柄从 303 增至 361，需更长时间复测。未证明满足空闲预算或不存在长期泄漏。
- 首次创建世界时，两服均报告超平坦生成配置缺少 layers，随后正常就绪。最终存档成功，退出码均为 0。解压两份 scoreboard.dat 核对独立分数 601 和 602，MCDR 配置哈希不变。关闭入口后的下一次采样按预期连接超时，未计入运行期。
- 按要求提前结束，未做重启读档、后两次故障注入、两小时完整运行或带玩家压测。仅对本轮已覆盖的 Windows 本地功能给出有条件通过结论。后续可开展 v0.3 开发，稳定发布前仍需补测。

### v0.2.1 实测记录

测试在 Windows 11 x64、Java 21.0.3、Python 3.11.9、MCDReforged 2.15.7 下进行。测试副本使用独立管道与节点库，服务端仅监听回环地址。每个组合都使用独立世界，核对 Orbit 就绪状态、中文 say、list、save-all flush 与正常退出。

| Minecraft 1.21.1 | 直启 | MCDR 托管 | handler |
|---|---|---|---|
| Vanilla | 通过 | 通过 | vanilla_handler |
| Paper 133 | 通过 | 通过 | bukkit_handler |
| Fabric Loader 0.20.1 | 通过 | 通过 | vanilla_handler |

原版验证了关窗期间继续响应及重连后日志回放。Paper 和 Fabric 各连续重启两次内层，核对外层 PID 不变，随后仅停游戏服并用 MCDR 状态命令确认。桌面实测覆盖明暗主题、六实例切换、Enter 发送、方向键历史和草稿恢复。自动化测试使用隔离 JAR，另覆盖 860 × 600 小窗口与启动失败。

本次为短时无玩家测试，未覆盖客户端实际加入、第三方插件、整合包、Linux 或长时间负载。测试服、授权文件、存档与日志均不入库。

### 必测场景

- Windows 本地和 Linux 远程分别运行 Vanilla、Paper、Fabric 的直启及 MCDR 组合，记录 OS、Java、Python、MCDR、核心构建与 handler。自定义 JAR 不承诺未知协议能力。
- 覆盖中文及空格目录、自定义工作目录、多个插件目录、shell 与 exec、未知 YAML 字段、旧编码、错误 handler、缺失 Python 包和禁用控制台。
- 验证仅停游戏服、完整关闭、内层重启、插件触发重启、外层退出残留 Java、重复点击、断线重连、Agent 重启和连续崩溃保护，检查不会重复启动。
- 验证 PIM 依赖冲突、插件重载失败、配置回滚、备份损坏、跨节点恢复、越权路径、凭据脱敏、旧协议及数据库迁移。真实服务端测试使用隔离目录和已授权的测试环境。

### 性能预算

初始目标为桌面空闲工作集 ≤150 MB、空闲 Agent ≤80 MB、空闲平均 CPU <1%、冷启动 ≤3 秒、常规交互 60 FPS。Java 和 MCDR 单独计量。默认 2 秒采样、每实例缓存 10,000 行并限制总字节数。历史指标降采样，日志落盘轮转。记录测试硬件、发布配置、实例数、采样区间与日志吞吐，压测后调整预算。

## 8. 官方依据

- [MCDR 安装与 Python 环境](https://docs.mcdreforged.com/zh-cn/latest/quick_start/install.html)、[首次启动](https://docs.mcdreforged.com/zh-cn/latest/quick_start/first_run.html)、[CLI](https://docs.mcdreforged.com/zh-cn/latest/cli/index.html)、[启动参数](https://docs.mcdreforged.com/zh-cn/latest/cli/start.html)
- [MCDR 配置与 handler](https://docs.mcdreforged.com/zh-cn/latest/configuration.html)、[服务端控制、权限、插件和 PIM 命令](https://docs.mcdreforged.com/zh-cn/latest/command/mcdr.html)
- [.NET 支持周期](https://dotnet.microsoft.com/en-us/platform/support/policy)、[Avalonia 平台支持](https://docs.avaloniaui.net/docs/supported-platforms)、[SignalR 身份验证和授权](https://learn.microsoft.com/aspnet/core/signalr/authn-and-authz)
- [Minecraft 服务端下载与协议](https://www.minecraft.net/en-us/download/server)、[Paper Java 要求](https://docs.papermc.io/paper/getting-started/)、[Paper 下载服务](https://docs.papermc.io/misc/downloads-service/)、[NeoForge 安装流程](https://docs.neoforged.net/user/docs/server/)

文档链接可能跟随上游更新。实现时对照锁定版本的帮助、发布说明和测试结果，不将最新文档直接视为旧版本能力。
