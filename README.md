# S9A1 / Server100

面向匹配 DNF100 客户端的本地服务端，包含 **C# / .NET 10 服务端、MySQL 8.4 存储、抓包工具、启动器、资源兼容工具和客户端测试插件源码**。

已接入账号、角色、城镇、技能、任务、资产、商店、邮件及格兰之森、天空之城和后续主线资源副本流程。当前支持范围和未完成项见[功能状态](Docs/Features.md)。

云服登录器与多账号适配的独立构建、初始化和验证边界见[云服登录器](CloudLauncher/README.md)。账号凭据和游戏存档统一使用一个 MySQL 数据库。

## 使用说明与免责声明

本项目由少数技术爱好者基于学习、研究与兴趣自发编写，仅在小范围内开展学习交流，不主动面向社会公众推广、传播。项目仅供个人在本机环境中进行单机学习与测试，不提供公网联机、对外运营或面向公众的在线游戏服务；程序所需的本机通信及构建依赖下载不属于上述对外服务。

本项目完全免费，不开展收费、销售、付费服务或其他商业经营活动，不以直接或间接营利为目的。请勿将本项目用于商业运营、收费服务或未经授权的对外传播。

涉及的游戏名称、商标、客户端、素材及其他第三方内容，其权利归相应权利人所有。本项目不代表相关权利人，亦不因本声明取得或授予任何第三方内容的使用、复制或传播许可。使用者应依法取得所需资源及相应使用权，并遵守适用法律与许可条款；项目许可状态及来源说明见 [LICENSE_STATUS](LICENSE_STATUS.md) 和[第三方来源与通知](THIRD_PARTY_NOTICES.md)。

本项目属于实验性软件，按现状提供，在法律允许范围内不对其稳定性、适用性或无错误运行作出保证。学习、免费及非商业用途不当然构成合法使用或免责依据；各方应依法就自身行为承担相应责任。本声明不排除或限制法律规定不得免除的责任，其效力以适用法律及实际事实为准。

## 启动

需要 Windows x64、Git、.NET 10 SDK、Windows PowerShell 5.1，以及匹配的完整客户端。启动器和资源兼容工具可从本仓库编译，首次编译需要访问 NuGet。

Git 仓库不提供 `Script.pvf`，需自行提供与客户端一致的 PVF 文件（支持自行修改）。一键启动可从客户端准备服务端副本，也可手动放到 `Server/Data/Pvf/Script.pvf` 后按[Setup](Docs/Setup.md)检查资源；服务端将其作为本地只读输入。

首次使用可直接双击“一键启动”或“编译并启动”：先关闭本项目旧会话，再打开新版登录器。在登录器选择包含 `DNF.exe` 的完整客户端目录，点击“启动游戏”后执行统一的资源准备、编译、服务端就绪检查及客户端启动。已保存的项目客户端目录或显式 `-ClientDirectory` 会带入登录器。登录器需要 WebView2 Runtime；首次使用、源码变化或产物损坏时自动编译，完整校验通过后复用 `Work/LauncherUI` 中的版本。`-NonInteractive` 和 `-ServerOnly` 继续直达原启动流程，不打开登录器。服务端缺少 PVF 时，从所选客户端准备非空 PVF 的本地副本，不限制固定大小或 SHA256；缺少启动器或资源兼容工具时，自动成对编译并安装。已有工具齐全时复用，“编译并启动”会强制重编译工具；两个日常入口均不执行开发自测。

也可提前单独编译并安装客户端工具：

```powershell
.\Tool\Commands\BUILD_CLIENT_TOOLS.bat -ClientDirectory "D:\DNF\DNF100"
```

此入口构建 `DNF100Launcher.exe` 与配套 `ResourceCompatibility`，按实际产物哈希登记到客户端 `LocalTools/SourceBuilds`；之后使用下面的日常启动入口。安装前关闭该客户端。仅编译时省略 `-ClientDirectory`，候选留在 `Work/ClientToolsBuild`。详细步骤见[客户端工具](ClientTools/README.md)。

| 入口 | 用途 |
| --- | --- |
| [一键启动.bat](一键启动.bat) | 关闭旧会话，按需编译并打开登录器；点击“启动游戏”继续统一启动 |
| [编译并启动.bat](编译并启动.bat) | 强制编译登录器；点击“启动游戏”后按需编译服务端、强制编译配套工具，不执行测试 |
| [一键关闭.bat](一键关闭.bat) | 关闭本项目登录器、客户端、兼容启动器、服务端和抓包窗口 |
| [工具菜单.bat](工具菜单.bat) | 配置、测试、日志、抓包和资源检查 |

登录器的“开启服务端”“关闭服务端”和源码模式“启动游戏”会在启动按钮上方显示阶段进度条、当前步骤、说明及已用时间。百分比随实际完成的阶段推进，编译或初始化等待期间保持当前进度；脚本成功退出并确认服务端状态后才显示 100%。失败保留出错阶段和原因，便于查看日志；在线同步继续使用更新面板中的独立进度。

服务端源码、SDK、构建配置和已安装产物校验一致时，所有登录器启动入口均跳过服务端编译；仅改登录器或仓库文档不会使服务端缓存失效。旧版安装回执缺少完整校验信息时会补做一次构建。编译优先使用本机 NuGet 缓存，只有缺少依赖时才需要下载。进度卡片分别显示编译部署和服务启动耗时，最近一次各阶段结果保存在本地 `Server/runtime/local-start-timing.json`；启动失败的耗时不代表就绪耗时。

找不到客户端或已保存路径失效时，在登录器重新选择完整客户端目录；文件缺失或准备失败会报错。验证和准备完成后，客户端与启动器路径保存在本机 `Server/config/local.json`。取消选择或构建失败时保留原配置，停止本次启动。

也可指定客户端目录：

```powershell
.\一键启动.bat -ClientDirectory "D:\DNF\DNF100"
```

默认连接 `127.0.0.1`，频道端口 `7001`、游戏端口 `10019`。当前客户端连接方案用于本机运行。详细配置见[开始使用](开始使用.md)和[Setup](Docs/Setup.md)。

## 编译与测试

从仓库根目录执行：

```powershell
.\Tool\Commands\BUILD.bat
.\Tool\Commands\TEST.bat
.\Tool\Commands\START_SERVER.bat
```

第三条命令仅启动服务端。构建输出位于 `Server/artifacts`；TEST默认快速smoke，使用独立合成数据，不需要客户端。普通修复可用`TEST.bat --group quests`或`--case '<用例名称子串>'`运行受影响回归；`--list`查看用例，`--rerun-failed '<JSON报告路径>'`复跑失败项。源码、配置和产物哈希匹配时复用构建，源码变化自动构建，`--rebuild`强制重编译。

公共静态检查与smoke使用 `.\Tool\Commands\CHECK.bat`，另需 Python 3，也可用`--group`/`--case`选择回归。完整basic用`CHECK.bat --all`或`TEST.bat --suite basic`显式执行，完整full用`TEST.bat --suite full`；完整套件按需要选择，不是普通修复的默认门槛。开发与验证要求见[CONTRIBUTING](CONTRIBUTING.md)、[AGENTS](AGENTS.md)和[Testing](Docs/Testing.md)。

## 构建 Release 发布包

双击根目录的[构建Release.bat](构建Release.bat)，或运行 `.\Tool\Commands\PUBLISH.bat`。脚本冻结当前源码，在临时隔离目录构建 Windows x64 自包含服务端，输出到 `dist/Server100-win-x64-时间戳/`，同时生成同名 ZIP 和 `.zip.sha256`。构建完成后显示路径；双击运行时窗口保留，便于查看成功或失败信息。

构建机器需要 Git、.NET 10 SDK、NuGet 访问、Zig 0.16.0，以及本地 `Server/Data/Pvf/Script.pvf`。收件人无需安装 .NET，解压后双击包内“一键启动.bat”，首次选择客户端目录，后续直接启动服务端和游戏。包内包含四个配套运行资源、自包含客户端启动工具与测试插件，首次配置默认开启本地 GM；不包含游戏客户端、玩家存档、个人配置或抓包工具。构建不启停现有服务，也不替换在线程序；未提交的当前源码会纳入快照并在发布身份中标记。详情见[程序包分发](Docs/Distribution.md)。

## 客户端测试插件

测试插件 QuickTest100 提供怪物秒杀与移速调整。已安装插件版本后，通过“一键启动”或“编译并启动”进入游戏，启动脚本会在游戏窗口就绪后自动加载。运行版本由 `runtime/plugins/QuickTest100/current.json` 指向 `releases/<版本>`；只有源码、没有已安装版本时不会自动加载。源码、安装边界与版本说明见 [Plugins/QuickTest100](Plugins/QuickTest100/README.md)。

每次加载后两项功能默认关闭。在游戏窗口处于前台时，单独按下并松开对应按键即可切换，再按一次关闭：

| 按键 | 功能 |
| --- | --- |
| 单独 Insert（Ins） | 开启后，在房间加载完成时秒杀已确认的敌对怪物，后续房间继续生效；保留友方和未确认对象。再次按下停止自动秒杀。 |
| 单独反引号 <code>`</code>（Esc 下方、数字 1 左侧） | 开启城镇移速 ×5、副本移速 ×3，换场景自动调整；再次按下恢复原始移速。 |

按住按键不会反复切换；后台输入以及 Ctrl、Shift、Alt、Win 组合键不触发插件开关。`Ctrl+Insert`、`Home`、`Ctrl+Home` 保留原游戏行为。

加载、开关和异常信息显示在游戏右侧系统消息页，前缀为 `[测试插件]`；看不到时先检查系统消息过滤。也可从仓库根目录运行以下入口查看当前游戏的插件日志：

```powershell
.\Tool\Commands\QUICKTEST_LOG.bat
```

插件日志为版本目录中的 `quicktest100-<游戏PID>.log`，加载日志位于插件运行根目录及版本目录的 `Logs`。关闭日志窗口不会关闭插件功能。加载失败或更新插件后，应退出游戏，再从启动入口重新进入，不要向同一游戏进程重复加载。插件需要匹配客户端版本，实际画面与功能效果仍由游戏内验收确认。

构建需要 PowerShell 7、.NET 10 SDK 和 Zig 0.16.0：

```powershell
pwsh -NoProfile -File .\Plugins\QuickTest100\BUILD.ps1 -Compiler "<zig.exe 路径>"
```

构建结果写入 `Plugins/QuickTest100/Work`。构建不自动部署；安装、版本选择和日志见[插件说明](Plugins/QuickTest100/README.md)。

## 游戏内 GM 命令

GM 命令默认关闭，与测试插件快捷键分别控制。当前支持本地账号 `local`。在本机 `Server/config/local.json` 的现有 `Gameplay` 对象中加入 `GmAccounts`，保留文件中的其他配置；下面仅展示需要合并的字段：

```json
{
  "Gameplay": {
    "GmAccounts": ["local"]
  }
}
```

保存后重新运行“一键启动”，让服务端授权和客户端启动器的 GM 桥接同时生效。使用本仓库配套启动器进入角色后，按 **Enter** 打开聊天框，输入命令并发送。命令使用英文小写、半角斜杠与空格；表中的“物品ID”“任务ID”“数量”须替换为当前 PVF 的数值 ID 和正整数，例如 `//item 1107 10`。移除 `GmAccounts` 中的账号或改为 `[]` 后重新启动，即可关闭权限。

| 命令 | 使用说明 |
| --- | --- |
| `//item 物品ID [数量]` | 发放支持的物品，数量省略时为 1；例如 `//item 1107 10`。必须在城镇就绪状态，仍检查包格、堆叠和负重。输入时不带方括号。 |
| `//quest 任务ID` | 在城镇强制接取已知且支持的任务，跳过等级和前置任务条件；仍检查职业分支和最多 20 个活动任务的容量。接取不等于完成目标。 |
| `//questclear2 任务ID` | 在城镇写入任务完成标记，并移除对应活动任务；不发经验、物品、SP 或觉醒奖励，也不扣交付材料。不能用它代替正常觉醒任务领奖。 |
| `//apc 编号 [等级] [阵营]` | 副本中召唤APC；例如 `//apc 5409`。等级默认-1（当前人物等级），阵营默认友方，也支持中立/敌方；详见[GM命令](Docs/Modules/Gm.md)。 |
| `//kill` | 角色存活且副本房间加载完成后，清除当前房间的活怪，沿现有流程处理经验、掉落及任务进度。这是一次性命令，换房后需要再次输入。 |

未知 ID、未支持的特殊物品或任务、职业不匹配、背包空间不足和场景不符会被拒绝。已经完成的任务不会重复修改；已经处理的怪物不会重复发奖。游戏内以背包、任务列表和怪物状态的实际更新为准；无变化时先检查授权、启动方式、场景及 ID，再查看服务端 `LocalGm*` 诊断。

目前聊天桥接只支持上表四种命令。点券发放使用独立的本机运营入口，不是聊天命令；详细权限、限制与运营入口见 [GM 说明](Docs/Modules/Gm.md)。

## 目录与数据

| 路径 | 内容 |
| --- | --- |
| `Server/src`、`Server/tests` | 服务端五项目源码与测试 |
| `Server/Data` | 频道脚本、sk.dat、资源解码配置及校验清单；PVF由用户在本地补齐 |
| `Plugins/QuickTest100` | 客户端测试插件源码 |
| `ClientTools` | 客户端启动与插件加载脚本 |
| `ClientTools/Launcher`、`ClientTools/ResourceCompatibility` | DNF100Launcher 与贴图、音乐、音效路径兼容工具源码及生成器 |
| `Tool` | 编译、启停、抓包和仓库检查工具 |
| `Docs` | 配置、协议、模块和开发说明 |

玩家数据库位于 `Server/runtime/data`；完整应用层原始帧和可解码明文写入 `Server/runtime/logs/frames.jsonl`，实时窗口日志位于 `Server/runtime/logs/captures/<id>/packets.log`。抓包与解码范围见[Capture](Docs/Capture.md)。

## 仓库范围

主分支为 `main`，远程地址为 [codeberg.org/hongye/S9A1](https://codeberg.org/hongye/S9A1)。服务端与测试插件位于同一仓库，服务端直接放在 `Server` 下。

仓库包含服务端、启动器、资源兼容工具、插件的源码、文档、配置示例，以及[资源清单](Server/Data/resource-manifest.json)中 `IncludedInGit=true` 的三个运行资源：频道脚本、sk.dat和资源解码配置。`Script.pvf` 保留在本地并由Git忽略，禁止重新加入跟踪；清单中的 PVF 大小与 SHA256 仅保留为来源参考，不限制本地修改。客户端、启动器二进制、编译输出、玩家数据库、本机配置和原始抓包不提交。后续上传步骤见[RepositoryUpload](Docs/RepositoryUpload.md)。

非官方研究项目，顶层许可证待定。保留[资源来源](Docs/BundledResources.md)、[许可状态](LICENSE_STATUS.md)和[第三方通知](THIRD_PARTY_NOTICES.md)。
