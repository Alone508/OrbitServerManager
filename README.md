# Orbit Server Manager

Orbit 是一款面向 Minecraft Java 版服主的服务器启动与管理工具，计划让用户在一个 Windows 桌面窗口中管理本机、家庭服务器和云主机上的多个实例。

**v0.3 支持本机下载和新建实例。** 可原地导入现有 Java 服务端或 MCDReforged（MCDR）目录，查看实时输出、发送命令并控制启停。远程节点尚未接入。

## 在 Windows 上运行

需要 .NET 10 SDK。使用系统 SDK 时，在仓库根目录执行 `powershell.exe -File .\eng\Start-Orbit.ps1`。如果 SDK 独立安装在 D 盘，可指定包含 `dotnet\dotnet.exe` 的开发目录。

```powershell
powershell.exe -File .\eng\Start-Orbit.ps1 -DevRoot D:\Codex\OrbitDev
```

Windows 默认启用软件渲染以减少桌面工作集。大量日志滚动时若希望降低 CPU 开销，可给脚本加 `-PlatformRendering`，或直接运行 `Orbit.exe --platform-rendering` 恢复 Avalonia 的平台选择。旧参数 `-SoftwareRendering` 仍可使用。

首次启动会将桌面端和 Agent 发布到 `artifacts/local-v03/`，以后默认复用。仅生成运行包可加 `-BuildOnly`。更新前先在 Orbit 内正常关闭所有实例并等待进程退出，再退出桌面和空闲的对应版本 Agent，最后加 `-Rebuild` 运行。关闭桌面窗口不会停止 Agent。

**从 0.2.x 升级时**，请注意这些版本共用 v2 管道和实例库。启动 0.3.0 前请先正常关闭已有实例，等待存档完成，再退出空闲的旧版 Agent。仅关闭桌面窗口会让新界面继续连接旧后台。

## 新建与下载

1. 在「新建与下载」选择 Vanilla、Paper、Fabric 或可信的本地可执行 JAR。正式版游戏版本需手动填写。Paper 构建号和 Fabric Loader 版本留空时自动选择稳定版。
2. 选择已有父目录，填写尚不存在的新目录、独立端口和堆上限。可以自动探测 Java、指定解释器或随实例下载 Temurin JRE。选择「仅下载 Java」时填写主版本，例如 21。自动安装目前支持 Windows x64。
3. 如需托管，指定可信的 Python 绝对路径、MCDR 精确版本与 handler。Orbit 在节点数据目录的 venvs 下创建独立环境，安装依赖并初始化配置。不要单独移动或删除该环境。
4. 解析并核对来源、版本、校验信息及路径。创建游戏服时须自行阅读并确认 [Minecraft EULA](https://www.minecraft.net/eula)。安装成功后实例保持停止，默认仅监听 127.0.0.1 并开启白名单。首次启动可能继续联网下载依赖。

## MCDR 管理

- 从实例页打开「MCDR 管理」。填写实际配置或权限文件相对路径后读取和编辑，也可编辑 config 目录下的 JSON/YAML。关闭整个实例后预览并确认写入。
- 点击「插件清单」读取配置中的插件目录。输入官方插件 ID 使用 PIM 下载预览，或选择可信本地文件。新装时目标路径留空，更新时填写原相对路径。核对版本、依赖和摘要后确认。PIM 单包下载不会自动安装插件依赖及额外 Python 包。
- 启用或禁用可再次切换撤销。移除或覆盖后，填写相同相对路径可预览恢复上一份备份。运行时可查询、加载、重载、卸载和试算依赖，实际结果以控制台为准。

## 导入和开服

1. **备份并停服**。先确认没有其他启动器或脚本管理同一实例。选择「导入已有服务器」，直启选 JAR 所在目录，MCDR 选包含 `config.yml` 与 `permission.yml` 的外层根目录。支持指定其他配置文件名。
2. **检查环境**。直启在多个 JAR 中指定文件名。按需指定 Java 或 MCDR 所在虚拟环境的 Python 绝对路径。留空时检测 JAVA_HOME、VIRTUAL_ENV 和 PATH。扫描会调用可信解释器查询版本，不执行服务端 JAR 或导入脚本。
3. **核对预览**。检查工作目录、端口、解释器、handler 和启动命令。MCDR 会按原命令执行脚本、加载插件，实际 Java 取决于该命令。仅对可信目录确认。确认后写入本机 SQLite 数据库，不移动存档。停服后重新扫描同一目录可以更新启动设置。
4. **启动**。Orbit 要求现有游戏目录中已由用户确认 `eula=true`。直启支持普通可执行 JAR，暂不解析启动脚本、参数文件或 JVM 预设。MCDR 模式可先仅启动外层，再启动、停止或重启游戏服。「关闭实例」会请求整个实例正常退出。
5. **控制台**。Enter 发送单行命令，上下键浏览当前实例的会话历史。普通命令和 `!!` 指令都经受管进程的标准输入发送。支持关键词和来源筛选，警告与错误按常见日志格式和标准错误流识别。清屏只清当前视图，切换实例会重置筛选并重新读取缓存。每个实例保留最近最多 1000 行或 1 MiB 的 UTF-16 文本，先到上限即淘汰较早的行。最小化后暂停读取，恢复窗口时按游标补读。会话进程退出后缓存消失。

MCDR 适配面向 2.13 及以上 2.x，集成测试使用 2.15.7。启动时使用本机用户目录中的临时配置副本，关闭高级控制台以兼容管道。运行期间重载配置读取副本，原配置发生变化后应完整停服并重新确认导入。游戏、插件和权限文件仍由真实服务端管理。

**运行期间请勿结束进程树。** Windows 正常情况下有两个 `Orbit.Agent.exe`。入口进程断开时，运行包内的桌面端会尝试重建入口，原会话进程继续监管游戏服。确认已连接并核对状态后再发送命令，Orbit 不自动重发。若会话进程也退出，旧标准输入无法重新附着。「待核验」表示仍可能存在游戏进程，请检查进程和端口，勿清除数据库标记或重复开服。

MCDR 托管的游戏服异常退出后，若 MCDR 还在运行，请等待它退出或选择「关闭实例」。只有确认内层已经停止后才能安全重新启动。升级运行包前请先正常关闭所有实例，再退出桌面和空闲入口，等待会话进程自动退出。

## 构建与测试

在配置了 .NET 10 的终端中运行以下命令。独立 SDK 的 PowerShell 环境变量示例见 [开发指南](AGENTS.md)。

```powershell
dotnet restore Orbit.slnx
dotnet build Orbit.slnx --no-restore
dotnet test Orbit.slnx --no-build
```

完整集成测试需要 PATH 中有 JDK（含 `javac` 和 `jar`），并将 `ORBIT_TEST_PYTHON` 指向安装了 MCDR 的隔离 Python。未设置该变量时跳过 MCDR 进程用例。测试仅使用临时编译的命令回显 JAR，不含 Minecraft 游戏文件。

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
